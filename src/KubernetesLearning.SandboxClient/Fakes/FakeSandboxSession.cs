using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.SandboxClient.Fakes.Scripts;
using KubernetesLearning.V1;
using Duration = Google.Protobuf.WellKnownTypes.Duration;

namespace KubernetesLearning.SandboxClient.Fakes;

/// <summary>
/// A scripted sandbox that needs no <c>envmgr</c>. It plays a named script on a timer: a snapshot first, then
/// revisioned diffs and the events they cause, with stable fake UIDs. Exec returns canned output, such as
/// <c>fake: ran kubectl get pods on the workstation</c>. <see cref="DropLink"/> and <see cref="RestoreLink"/> act
/// out a link that drops and comes back.
/// </summary>
public sealed class FakeSandboxSession : ISandboxSession
{
    /// <summary>The script played when none is named.</summary>
    public const string DefaultScript = "steady";

    private readonly Channel<HarnessFrame> _frames =
        Channel.CreateUnbounded<HarnessFrame>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly FakeCluster _cluster = new();
    private readonly IFakeScript _script;
    private readonly TimeProvider _time;
    private readonly Task _run;
    private SandboxLink _link = SandboxLink.Live;
    private bool _snapshotPending;
    private DateTimeOffset? _lastStateAt;
    private int _disposed;

    /// <summary>Opens a fake session and starts its script.</summary>
    /// <param name="sandboxId">The sandbox ID it reports. The fake UIDs are derived from it.</param>
    /// <param name="script">One of <see cref="Scripts"/>, in any case.</param>
    /// <param name="time">The clock the script runs on; the system clock when null.</param>
    /// <exception cref="ArgumentException">The script is unknown.</exception>
    public FakeSandboxSession(string sandboxId, string script = DefaultScript, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);
        ArgumentNullException.ThrowIfNull(script);
        SandboxId = sandboxId;
        _time = time ?? TimeProvider.System;
        _script = FakeScripts.Create(script, sandboxId)
            ?? throw new ArgumentException($"There is no fake script named '{script}'. The scripts are {string.Join(", ", Scripts)}.", nameof(script));

        var now = _time.GetUtcNow();
        _script.Seed(_cluster);
        _cluster.Commit(now);
        Push(new HarnessFrame { Snapshot = _cluster.Snapshot(now) }, now);
        _run = RunAsync(_stopping.Token);
    }

    /// <summary>The script names <c>Sandbox__FakeScript</c> accepts.</summary>
    public static IReadOnlyList<string> Scripts => FakeScripts.Names;

    /// <inheritdoc/>
    public string SandboxId { get; }

    /// <inheritdoc/>
    public IAsyncEnumerable<HarnessFrame> State => _frames.Reader.ReadAllAsync();

    /// <inheritdoc/>
    public SandboxLink Link
    {
        get
        {
            lock (_gate)
            {
                return _link;
            }
        }
    }

    /// <inheritdoc/>
    public event EventHandler<LinkChangedEventArgs>? LinkChanged;

    /// <inheritdoc/>
    public Task<ExecResult> ExecAsync(Target target, IReadOnlyList<string> argv, Actor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(argv);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        var started = _time.GetTimestamp();
        var exit = new ExecExit { RequestId = Guid.NewGuid().ToString() };
        var (place, error) = Check(target, argv, actor);
        if (error is not null)
        {
            exit.Error = error;
            return Task.FromResult(new ExecResult(ByteString.Empty, ByteString.Empty, exit));
        }

        exit.Duration = Duration.FromTimeSpan(_time.GetElapsedTime(started));
        var output = ByteString.CopyFromUtf8($"fake: ran {string.Join(' ', argv)} on {place}\n");
        return Task.FromResult(new ExecResult(output, ByteString.Empty, exit));
    }

    /// <inheritdoc/>
    /// <remarks>While the link is reconnecting this does nothing; a snapshot follows when the link comes back.</remarks>
    public Task RequestSnapshotAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            Push(new HarnessFrame { Snapshot = _cluster.Snapshot(now) }, now);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Acts out a dropped link: <see cref="Link"/> goes <see cref="SandboxLink.Reconnecting"/>, no frames arrive and
    /// commands fail with <c>UNAVAILABLE</c> until <see cref="RestoreLink"/>. The script keeps running meanwhile.
    /// </summary>
    public void DropLink()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        LinkChangedEventArgs changed;
        lock (_gate)
        {
            if (_link == SandboxLink.Reconnecting)
            {
                return;
            }

            _link = SandboxLink.Reconnecting;
            changed = new LinkChangedEventArgs(_link, 1, _lastStateAt);
        }

        LinkChanged?.Invoke(this, changed);
    }

    /// <summary>Brings a dropped link back: <see cref="Link"/> goes <see cref="SandboxLink.Live"/>, then a fresh snapshot arrives.</summary>
    public void RestoreLink()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        LinkChangedEventArgs changed;
        lock (_gate)
        {
            if (_link == SandboxLink.Live)
            {
                return;
            }

            _link = SandboxLink.Live;
            _snapshotPending = true;
            changed = new LinkChangedEventArgs(_link, 0, _lastStateAt);
        }

        LinkChanged?.Invoke(this, changed);
        lock (_gate)
        {
            if (_snapshotPending)
            {
                var now = _time.GetUtcNow();
                Push(new HarnessFrame { Snapshot = _cluster.Snapshot(now) }, now);
            }
        }
    }

    /// <summary>Stops the script and ends <see cref="State"/> once its buffered frames are read.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            await _run.ConfigureAwait(false);
        }
        finally
        {
            _frames.Writer.TryComplete();
            _stopping.Dispose();
        }
    }

    private (string Place, Error? Error) Check(Target target, IReadOnlyList<string> argv, Actor actor)
    {
        if (Link != SandboxLink.Live)
        {
            return ("", Fail(ErrorCode.Unavailable, "The link to the sandbox is reconnecting.", retryable: true));
        }

        if (argv.Count == 0 || string.IsNullOrEmpty(argv[0]))
        {
            return ("", Fail(ErrorCode.InvalidArgument, "The command is empty."));
        }

        if (actor == Actor.Unspecified)
        {
            return ("", Fail(ErrorCode.InvalidArgument, "The command has no actor."));
        }

        return target.MachineCase switch
        {
            Target.MachineOneofCase.Workstation => ("the workstation", null),
            Target.MachineOneofCase.Node when _script.Nodes.Contains(target.Node) => (target.Node, null),
            Target.MachineOneofCase.Node => ("", Fail(ErrorCode.NotFound, $"There is no node named '{target.Node}'.")),
            Target.MachineOneofCase.None => ("", Fail(ErrorCode.InvalidArgument, "The command has no target.")),
            _ => ("", Fail(ErrorCode.InvalidArgument, "The command's target is unknown.")),
        };
    }

    private static Error Fail(ErrorCode code, string message, bool retryable = false) =>
        new() { Code = code, Message = message, Retryable = retryable };

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        if (_script.Steps.Count == 0)
        {
            return;
        }

        try
        {
            while (true)
            {
                foreach (var step in _script.Steps)
                {
                    await Task.Delay(step.Delay, _time, cancellationToken).ConfigureAwait(false);
                    lock (_gate)
                    {
                        var now = _time.GetUtcNow();
                        var events = step.Apply(_cluster, now);
                        if (_cluster.Commit(now) is { } diff)
                        {
                            Push(new HarnessFrame { Diff = diff }, now);
                        }

                        foreach (var clusterEvent in events)
                        {
                            Push(new HarnessFrame { ClusterEvent = clusterEvent }, now);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
    }

    private void Push(HarnessFrame frame, DateTimeOffset at)
    {
        if (_link != SandboxLink.Live)
        {
            return;
        }

        if (_snapshotPending)
        {
            if (frame.BodyCase != HarnessFrame.BodyOneofCase.Snapshot)
            {
                return;
            }

            _snapshotPending = false;
        }

        if (_frames.Writer.TryWrite(frame))
        {
            _lastStateAt = at;
        }
    }
}

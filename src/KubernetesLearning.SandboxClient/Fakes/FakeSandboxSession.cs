using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.SandboxClient.Fakes.Scripts;
using KubernetesLearning.V1;
using Duration = Google.Protobuf.WellKnownTypes.Duration;

namespace KubernetesLearning.SandboxClient.Fakes;

public sealed class FakeSandboxSession : ISandboxSession
{
    public const string DefaultScript = "steady";

    private readonly Channel<HarnessFrame> frames =
        Channel.CreateUnbounded<HarnessFrame>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly FakeCluster cluster = new();
    private readonly IFakeScript script;
    private readonly TimeProvider time;
    private readonly Task run;
    private SandboxLink link = SandboxLink.Live;
    private bool snapshotPending;
    private DateTimeOffset? lastStateAt;
    private int disposed;

    public FakeSandboxSession(string sandboxId, string script = DefaultScript, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);
        ArgumentNullException.ThrowIfNull(script);
        SandboxId = sandboxId;
        this.time = time ?? TimeProvider.System;
        this.script = FakeScripts.Create(script, sandboxId)
            ?? throw new ArgumentException($"There is no fake script named '{script}'. The scripts are {string.Join(", ", Scripts)}.", nameof(script));

        var now = this.time.GetUtcNow();
        this.script.Seed(cluster);
        cluster.Commit(now);
        Push(new HarnessFrame { Snapshot = cluster.Snapshot(now) }, now);
        run = RunAsync(stopping.Token);
    }

    public static IReadOnlyList<string> Scripts => FakeScripts.Names;

    public string SandboxId { get; }

    public IAsyncEnumerable<HarnessFrame> State => frames.Reader.ReadAllAsync();

    public SandboxLink Link
    {
        get
        {
            lock (gate)
            {
                return link;
            }
        }
    }

    public event EventHandler<LinkChangedEventArgs>? LinkChanged;

    public Task<ExecResult> ExecAsync(Target target, IReadOnlyList<string> argv, Actor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(argv);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        var started = time.GetTimestamp();
        var exit = new ExecExit { RequestId = Guid.NewGuid().ToString() };
        var (place, error) = Check(target, argv, actor);
        if (error is not null)
        {
            exit.Error = error;
            return Task.FromResult(new ExecResult(ByteString.Empty, ByteString.Empty, exit));
        }

        exit.Duration = Duration.FromTimeSpan(time.GetElapsedTime(started));
        var output = ByteString.CopyFromUtf8($"fake: ran {string.Join(' ', argv)} on {place}\n");
        return Task.FromResult(new ExecResult(output, ByteString.Empty, exit));
    }

    public Task RequestSnapshotAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var now = time.GetUtcNow();
            Push(new HarnessFrame { Snapshot = cluster.Snapshot(now) }, now);
        }

        return Task.CompletedTask;
    }

    public void DropLink()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        LinkChangedEventArgs changed;
        lock (gate)
        {
            if (link == SandboxLink.Reconnecting)
            {
                return;
            }

            link = SandboxLink.Reconnecting;
            changed = new LinkChangedEventArgs(link, 1, lastStateAt);
        }

        LinkChanged?.Invoke(this, changed);
    }

    public void RestoreLink()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        LinkChangedEventArgs changed;
        lock (gate)
        {
            if (link == SandboxLink.Live)
            {
                return;
            }

            link = SandboxLink.Live;
            snapshotPending = true;
            changed = new LinkChangedEventArgs(link, 0, lastStateAt);
        }

        LinkChanged?.Invoke(this, changed);
        lock (gate)
        {
            if (snapshotPending)
            {
                var now = time.GetUtcNow();
                Push(new HarnessFrame { Snapshot = cluster.Snapshot(now) }, now);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        await stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            await run.ConfigureAwait(false);
        }
        finally
        {
            frames.Writer.TryComplete();
            stopping.Dispose();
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
            Target.MachineOneofCase.Node when script.Nodes.Contains(target.Node) => (target.Node, null),
            Target.MachineOneofCase.Node => ("", Fail(ErrorCode.NotFound, $"There is no node named '{target.Node}'.")),
            Target.MachineOneofCase.None => ("", Fail(ErrorCode.InvalidArgument, "The command has no target.")),
            _ => ("", Fail(ErrorCode.InvalidArgument, "The command's target is unknown.")),
        };
    }

    private static Error Fail(ErrorCode code, string message, bool retryable = false) =>
        new() { Code = code, Message = message, Retryable = retryable };

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        if (script.Steps.Count == 0)
        {
            return;
        }

        try
        {
            while (true)
            {
                foreach (var step in script.Steps)
                {
                    await Task.Delay(step.Delay, time, cancellationToken).ConfigureAwait(false);
                    lock (gate)
                    {
                        var now = time.GetUtcNow();
                        var events = step.Apply(cluster, now);
                        if (cluster.Commit(now) is { } diff)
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
        if (link != SandboxLink.Live)
        {
            return;
        }

        if (snapshotPending)
        {
            if (frame.BodyCase != HarnessFrame.BodyOneofCase.Snapshot)
            {
                return;
            }

            snapshotPending = false;
        }

        if (frames.Writer.TryWrite(frame))
        {
            lastStateAt = at;
        }
    }
}

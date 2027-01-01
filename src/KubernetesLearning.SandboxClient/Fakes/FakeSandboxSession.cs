using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.SandboxClient.Fakes.Scripts;
using KubernetesLearning.SandboxClient.Fakes.Terminals;
using KubernetesLearning.SandboxClient.Terminals;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;
using Duration = Google.Protobuf.WellKnownTypes.Duration;

namespace KubernetesLearning.SandboxClient.Fakes;

public sealed class FakeSandboxSession : ISandboxSession
{
    public const string DefaultScript = "steady";

    private readonly Channel<HarnessFrame> frames =
        Channel.CreateUnbounded<HarnessFrame>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock gate = new();
    private readonly Lock opening = new();
    private readonly List<(string Id, string? Node, FakeTerminal Terminal)> terminals = [];
    private readonly CancellationTokenSource stopping = new();
    private readonly FakeCluster cluster = new();
    private readonly IFakeScript script;
    private readonly IFakeScenario? scenario;
    private readonly TimeProvider time;
    private readonly CancellationToken closing;
    private readonly Task run;
    private ClusterStatus status = new();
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
        scenario = this.script as IFakeScenario;
        closing = stopping.Token;
        run = RunAsync(closing);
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

    public Task<TerminalOpenResult> OpenTerminalAsync(Target target, uint cols, uint rows, CancellationToken cancellationToken = default) =>
        OpenTerminalAsync(Guid.NewGuid().ToString(), target, cols, rows, cancellationToken);

    public Task<TerminalOpenResult> OpenTerminalAsync(
        string terminalId, Target target, uint cols, uint rows, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(terminalId);
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var node = target.MachineCase == Target.MachineOneofCase.Node ? target.Node : null;
        lock (opening)
        {
            terminals.RemoveAll(terminal => !terminal.Terminal.IsOpen);
            if ((LinkProblem() ?? Locate(target).Error ?? NodeProblem(node) ?? TerminalSize.Check(cols, rows)) is { } problem)
            {
                return Task.FromResult(new TerminalOpenResult(null, problem));
            }

            if (terminals.Count >= TerminalLimits.MaxOpen)
            {
                return Task.FromResult(new TerminalOpenResult(null, TerminalLimits.Reached));
            }

            if (terminals.Exists(terminal => terminal.Id == terminalId))
            {
                return Task.FromResult(new TerminalOpenResult(null, TerminalLimits.AlreadyOpen));
            }

            var opened = new FakeTerminal(new FakeShell(Kubectl, node, scenario is null || node is not null ? null : Fix), LinkProblem, cols, rows, closing);
            terminals.Add((terminalId, node, opened));
            return Task.FromResult(new TerminalOpenResult(opened, null));
        }
    }

    public Task<CheckRunResult> CheckAsync(IReadOnlyList<CheckSpec> checks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if ((LinkProblem() ?? ClusterProblem() ?? ScenarioProblem()) is { } problem)
            {
                return Task.FromResult(new CheckRunResult([], problem));
            }

            return Task.FromResult(new CheckRunResult([.. checks.Select(check => FakeChecks.Run(cluster, check, scenario!.IsSolved))], null));
        }
    }

    public Task<ApplyResult> ApplyAsync(string yaml, Actor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var result = new ApplyResult { RequestId = Guid.NewGuid().ToString() };
        lock (gate)
        {
            result.Error = actor == Actor.Unspecified
                ? Fail(ErrorCode.InvalidArgument, "The apply has no actor.")
                : LinkProblem() ?? ClusterProblem() ?? (actor == Actor.Scenario ? ScenarioProblem() : null);
            if (result.Error is not null)
            {
                return Task.FromResult(result);
            }

            if (FakeApply.Run(cluster, yaml) is not { } applied)
            {
                result.Error = Fail(ErrorCode.InvalidArgument, "Every document needs an apiVersion, a kind and a name.");
                return Task.FromResult(result);
            }

            result.Applied.AddRange(applied);
            if (actor == Actor.Scenario)
            {
                Change(scenario!.Break);
            }
        }

        return Task.FromResult(result);
    }

    public Task<ManifestResult> ReadManifestAsync(string entityId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entityId);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var result = new ManifestResult { RequestId = Guid.NewGuid().ToString() };
        lock (gate)
        {
            if ((LinkProblem() ?? ClusterProblem()) is { } problem)
            {
                result.Error = problem;
            }
            else if (cluster.Find(entityId) is { } entity)
            {
                result.Manifest = new Manifest { EntityId = entityId, Revision = cluster.Revision, Yaml = FakeManifest.Write(cluster, entity) };
            }
            else
            {
                result.Error = Fail(ErrorCode.NotFound, "That resource doesn't exist any more.");
            }
        }

        return Task.FromResult(result);
    }

    public Task RequestSnapshotAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (Booted)
            {
                PushSnapshot(time.GetUtcNow());
            }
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
            var now = time.GetUtcNow();
            PushStatus(now);
            if (Booted && snapshotPending)
            {
                PushSnapshot(now);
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
        if (LinkProblem() is { } problem)
        {
            return ("", problem);
        }

        if (argv.Count == 0 || string.IsNullOrEmpty(argv[0]))
        {
            return ("", Fail(ErrorCode.InvalidArgument, "The command is empty."));
        }

        if (actor == Actor.Unspecified)
        {
            return ("", Fail(ErrorCode.InvalidArgument, "The command has no actor."));
        }

        return Locate(target);
    }

    private (string Place, Error? Error) Locate(Target target) =>
        target.MachineCase switch
        {
            Target.MachineOneofCase.Workstation => ("the workstation", null),
            Target.MachineOneofCase.Node when script.Nodes.Contains(target.Node) => (target.Node, null),
            Target.MachineOneofCase.Node => ("", Fail(ErrorCode.NotFound, $"There is no node named '{target.Node}'.")),
            Target.MachineOneofCase.None => ("", Fail(ErrorCode.InvalidArgument, "There is no target.")),
            _ => ("", Fail(ErrorCode.InvalidArgument, "The target is unknown.")),
        };

    private Error? NodeProblem(string? node)
    {
        lock (gate)
        {
            return node is null || cluster.OfKind("Node").Any(entity => entity.Name == node && entity.Status.Health == Health.Ok)
                ? null
                : Fail(ErrorCode.Unavailable, $"Couldn't reach {node} over ssh.", retryable: true);
        }
    }

    private void LoseTerminals()
    {
        lock (opening)
        {
            foreach (var (_, _, terminal) in terminals.Where(terminal => NodeProblem(terminal.Node) is not null))
            {
                terminal.LoseNode();
            }
        }
    }

    private bool Booted => cluster.Revision > 0;

    private Error? LinkProblem() => Link == SandboxLink.Live
        ? null
        : Fail(ErrorCode.Unavailable, "The link to the sandbox is reconnecting.", retryable: true);

    private string? Kubectl(IReadOnlyList<string> args)
    {
        lock (gate)
        {
            return Booted
                ? FakeKubectl.Run(cluster, args, time.GetUtcNow())
                : $"The connection to the server {script.Nodes[0]}:6443 was refused - did you specify the right host or port?\n";
        }
    }

    private string Fix()
    {
        lock (gate)
        {
            if (!Booted)
            {
                return "The cluster is still starting. Try again in a moment.\n";
            }

            if (scenario!.IsSolved)
            {
                return "Nothing is broken.\n";
            }

            Change(scenario.Solve);
            return "Fixed. The checks pass now.\n";
        }
    }

    private void Change(Action<FakeCluster> change)
    {
        var now = time.GetUtcNow();
        change(cluster);
        if (cluster.Commit(now) is { } diff)
        {
            Push(new HarnessFrame { Diff = diff }, now);
        }
    }

    private Error? ClusterProblem() => Booted
        ? null
        : Fail(ErrorCode.Unavailable, "The cluster is still starting.", retryable: true);

    private Error? ScenarioProblem() => scenario is null
        ? Fail(ErrorCode.InvalidArgument, "This fake script has no scenario. Set Sandbox__FakeScript to scenario.")
        : null;

    private static Error Fail(ErrorCode code, string message, bool retryable = false) =>
        new() { Code = code, Message = message, Retryable = retryable };

    private async Task RunAsync(CancellationToken cancellationToken) =>
        await Attempt.UnlessCancelledAsync(
            async () =>
            {
                await BootAsync(cancellationToken).ConfigureAwait(false);
                if (script.Steps.Count > 0)
                {
                    await PlayAsync(cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);

    private async Task BootAsync(CancellationToken cancellationToken)
    {
        foreach (var stage in FakeBoot.Stages(script.Nodes))
        {
            await Task.Delay(stage.Delay, time, cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                var now = time.GetUtcNow();
                status = new ClusterStatus { Phase = stage.Phase, Message = stage.Message };
                PushStatus(now);
                if (stage.Phase == ClusterPhase.Ready)
                {
                    script.Seed(cluster);
                    cluster.Commit(now);
                    PushSnapshot(now);
                }
            }
        }
    }

    private async Task PlayAsync(CancellationToken cancellationToken)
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

                LoseTerminals();
            }
        }
    }

    private void PushStatus(DateTimeOffset at) => Push(new HarnessFrame { ClusterStatus = status.Clone() }, at);

    private void PushSnapshot(DateTimeOffset at) => Push(new HarnessFrame { Snapshot = cluster.Snapshot(at) }, at);

    private void Push(HarnessFrame frame, DateTimeOffset at)
    {
        if (link != SandboxLink.Live)
        {
            return;
        }

        if (snapshotPending && frame.BodyCase != HarnessFrame.BodyOneofCase.ClusterStatus)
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

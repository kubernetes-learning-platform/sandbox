using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

public interface ISandboxSession : IAsyncDisposable
{
    string SandboxId { get; }

    IAsyncEnumerable<HarnessFrame> State { get; }

    SandboxLink Link { get; }

    event EventHandler<LinkChangedEventArgs>? LinkChanged;

    Task<ExecResult> ExecAsync(Target target, IReadOnlyList<string> argv, Actor actor, CancellationToken cancellationToken = default);

    Task<TerminalOpenResult> OpenTerminalAsync(string terminalId, Target target, uint cols, uint rows, CancellationToken cancellationToken = default);

    Task<TerminalOpenResult> OpenTerminalAsync(Target target, uint cols, uint rows, CancellationToken cancellationToken = default);

    Task<TerminalOpenResult> OpenTerminalAsync(uint cols, uint rows, CancellationToken cancellationToken = default) =>
        OpenTerminalAsync(new Target { Workstation = new Workstation() }, cols, rows, cancellationToken);

    Task<CheckRunResult> CheckAsync(IReadOnlyList<CheckSpec> checks, CancellationToken cancellationToken = default);

    Task<ApplyResult> ApplyAsync(string yaml, Actor actor, CancellationToken cancellationToken = default);

    Task<ManifestResult> ReadManifestAsync(string entityId, CancellationToken cancellationToken = default);

    Task RequestSnapshotAsync(CancellationToken cancellationToken = default);
}

using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

public interface ISandboxSession : IAsyncDisposable
{
    string SandboxId { get; }

    IAsyncEnumerable<HarnessFrame> State { get; }

    SandboxLink Link { get; }

    event EventHandler<LinkChangedEventArgs>? LinkChanged;

    Task<ExecResult> ExecAsync(Target target, IReadOnlyList<string> argv, Actor actor, CancellationToken cancellationToken = default);

    Task<TerminalOpenResult> OpenTerminalAsync(Target target, uint cols, uint rows, CancellationToken cancellationToken = default);

    Task<TerminalOpenResult> OpenTerminalAsync(uint cols, uint rows, CancellationToken cancellationToken = default) =>
        OpenTerminalAsync(new Target { Workstation = new Workstation() }, cols, rows, cancellationToken);

    Task RequestSnapshotAsync(CancellationToken cancellationToken = default);
}

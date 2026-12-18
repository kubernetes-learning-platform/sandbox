namespace KubernetesLearning.EnvManager.Providers;

public interface ISandboxProvider
{
    IReadOnlyList<string> Nodes { get; }

    event EventHandler<SandboxExitedEventArgs>? Exited;

    Task CreateAsync(SandboxSpec spec, CancellationToken cancellationToken);

    Task DestroyAsync(string sandboxId, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<string>> ListAsync(CancellationToken cancellationToken);

    void Adopt(string sandboxId);
}

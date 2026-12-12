namespace KubernetesLearning.SandboxClient;

public interface ISandboxSessionFactory
{
    Task<ISandboxSession> OpenAsync(string sandboxId, string? host, CancellationToken cancellationToken = default);
}

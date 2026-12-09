namespace KubernetesLearning.SandboxClient;

/// <summary>
/// Opens sessions. <see cref="SandboxClientServiceCollectionExtensions.AddSandboxClient"/> registers the one that
/// <c>Sandbox__Mode</c> picks.
/// </summary>
public interface ISandboxSessionFactory
{
    /// <summary>Opens a session for a sandbox.</summary>
    /// <param name="sandboxId">The sandbox's ID.</param>
    /// <param name="host">The gRPC address of the <c>envmgr</c> that runs it, as in <c>Sandbox.host</c>. The fake ignores it.</param>
    /// <param name="cancellationToken">Cancels the open.</param>
    Task<ISandboxSession> OpenAsync(string sandboxId, string? host, CancellationToken cancellationToken = default);
}

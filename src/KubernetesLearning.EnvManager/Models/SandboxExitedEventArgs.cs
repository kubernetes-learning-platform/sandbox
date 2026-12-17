namespace KubernetesLearning.EnvManager.Providers;

public sealed class SandboxExitedEventArgs(string sandboxId, string reason) : EventArgs
{
    public string SandboxId { get; } = sandboxId;

    public string Reason { get; } = reason;
}

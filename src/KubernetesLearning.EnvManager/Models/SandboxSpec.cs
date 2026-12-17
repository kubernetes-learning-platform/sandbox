namespace KubernetesLearning.EnvManager.Providers;

public sealed record SandboxSpec(string Id, string Token)
{
    public override string ToString() => $"SandboxSpec {{ Id = {Id} }}";
}

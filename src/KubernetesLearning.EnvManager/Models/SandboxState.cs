namespace KubernetesLearning.EnvManager.Lifecycle;

public sealed record SandboxState(
    string Id,
    string TokenSha256,
    DateTimeOffset CreatedAt,
    bool Finished = false,
    string? RequestId = null);

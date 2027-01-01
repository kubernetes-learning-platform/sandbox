using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

public sealed record CheckRunResult(IReadOnlyList<CheckResult> Results, Error? Error);

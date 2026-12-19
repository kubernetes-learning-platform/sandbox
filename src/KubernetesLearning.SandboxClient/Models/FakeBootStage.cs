using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

internal sealed record FakeBootStage(TimeSpan Delay, ClusterPhase Phase, string Message);

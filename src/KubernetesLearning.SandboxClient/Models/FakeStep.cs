using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed record FakeStep(TimeSpan Delay, Func<FakeCluster, DateTimeOffset, IReadOnlyList<ClusterEvent>> Apply);

using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal interface IFakeScript
{
    IReadOnlyList<string> Nodes { get; }

    IReadOnlyList<FakeStep> Steps { get; }

    void Seed(FakeCluster cluster);
}

internal sealed record FakeStep(TimeSpan Delay, Func<FakeCluster, DateTimeOffset, IReadOnlyList<ClusterEvent>> Apply);

using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal interface IFakeScript
{
    IReadOnlyList<string> Nodes { get; }

    IReadOnlyList<FakeStep> Steps { get; }

    void Seed(FakeCluster cluster);
}

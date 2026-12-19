using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

internal static class FakeBoot
{
    private static readonly TimeSpan stageTime = TimeSpan.FromSeconds(2);

    public static IReadOnlyList<FakeBootStage> Stages(IReadOnlyList<string> nodes) =>
    [
        new(TimeSpan.Zero, ClusterPhase.Booting, "The nodes are starting."),
        new(stageTime, ClusterPhase.NodesUp, "Every node runs. The control plane is starting."),
        new(stageTime, ClusterPhase.ControlPlaneReady, $"{nodes[0]} is Ready. The workers are joining."),
        new(stageTime, ClusterPhase.Ready, $"{string.Join(", ", nodes)} are Ready."),
    ];
}

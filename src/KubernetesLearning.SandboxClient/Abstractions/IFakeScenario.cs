namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal interface IFakeScenario : IFakeScript
{
    bool IsSolved { get; }

    void Solve(FakeCluster cluster);

    void Break(FakeCluster cluster);
}

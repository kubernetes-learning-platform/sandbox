using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

/// <summary>A scripted cluster: what it starts with, and the steps it repeats for as long as the session lives.</summary>
internal interface IFakeScript
{
    /// <summary>The node names, which exec accepts as targets.</summary>
    IReadOnlyList<string> Nodes { get; }

    /// <summary>The steps, played in order and then again from the first.</summary>
    IReadOnlyList<FakeStep> Steps { get; }

    /// <summary>Puts the starting cluster into an empty graph.</summary>
    void Seed(FakeCluster cluster);
}

/// <summary>One step: wait, then change the graph and return the events the change caused.</summary>
internal sealed record FakeStep(TimeSpan Delay, Func<FakeCluster, DateTimeOffset, IReadOnlyList<ClusterEvent>> Apply);

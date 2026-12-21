using KubernetesLearning.Harness.Watch;

namespace KubernetesLearning.Harness.Topology;

public sealed class TopologyModel(TimeProvider time)
{
    public TopologyGraph? Current { get; private set; }

    public void Update(ClusterWatch cluster)
    {
        var (entities, edges) = TopologyBuilder.Build(cluster);
        if (Current is not { } before)
        {
            Current = new TopologyGraph(1, time.GetUtcNow(), entities, edges);
        }
        else if (!before.HasSameContent(entities, edges))
        {
            Current = new TopologyGraph(before.Revision + 1, time.GetUtcNow(), entities, edges);
        }
    }
}

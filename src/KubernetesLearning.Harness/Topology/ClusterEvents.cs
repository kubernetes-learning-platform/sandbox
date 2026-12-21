using Google.Protobuf.WellKnownTypes;
using KubernetesLearning.Harness.Watch;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Topology;

public static class ClusterEvents
{
    public static ClusterEvent From(KubeEvent item, TopologyGraph graph, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(graph);
        return new ClusterEvent
        {
            Id = item.Metadata.Uid,
            At = Timestamp.FromDateTimeOffset(item.At ?? now),
            InvolvedId = InvolvedId(item.InvolvedObject, graph),
            Warning = item.Type == "Warning",
            Reason = item.Reason ?? string.Empty,
            Message = item.Message ?? string.Empty,
            Count = item.Times,
        };
    }

    private static string InvolvedId(KubeEvent.Involved? involved, TopologyGraph graph)
    {
        if (involved?.Uid is { } uid && graph.Entities.ContainsKey(uid))
        {
            return uid;
        }

        return involved is { Kind: "Node", Name: { } name }
            ? graph.Entities.Values.FirstOrDefault(entity => entity.Kind == "Node" && entity.Name == name)?.Id ?? string.Empty
            : string.Empty;
    }
}

using Google.Protobuf.WellKnownTypes;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Topology;

public sealed class TopologyGraph(
    ulong revision,
    DateTimeOffset at,
    IReadOnlyDictionary<string, Entity> entities,
    IReadOnlyDictionary<string, Edge> edges)
{
    public ulong Revision { get; } = revision;

    public DateTimeOffset At { get; } = at;

    public IReadOnlyDictionary<string, Entity> Entities { get; } = entities;

    public IReadOnlyDictionary<string, Edge> Edges { get; } = edges;

    public bool HasSameContent(IReadOnlyDictionary<string, Entity> entities, IReadOnlyDictionary<string, Edge> edges) =>
        Changed(Entities, entities).Count == 0
        && Removed(Entities, entities).Count == 0
        && Changed(Edges, edges).Count == 0
        && Removed(Edges, edges).Count == 0;

    public TopologySnapshot ToSnapshot() => new()
    {
        Revision = Revision,
        At = Timestamp.FromDateTimeOffset(At),
        Entities = { Entities.Values },
        Edges = { Edges.Values },
    };

    public TopologyDiff DiffFrom(TopologyGraph earlier)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        return new TopologyDiff
        {
            FromRevision = earlier.Revision,
            ToRevision = Revision,
            At = Timestamp.FromDateTimeOffset(At),
            UpsertedEntities = { Changed(earlier.Entities, Entities) },
            RemovedEntityIds = { Removed(earlier.Entities, Entities) },
            UpsertedEdges = { Changed(earlier.Edges, Edges) },
            RemovedEdgeIds = { Removed(earlier.Edges, Edges) },
        };
    }

    private static List<T> Changed<T>(IReadOnlyDictionary<string, T> before, IReadOnlyDictionary<string, T> after)
        where T : class =>
        [.. after.Where(item => !item.Value.Equals(before.GetValueOrDefault(item.Key))).Select(item => item.Value)];

    private static List<string> Removed<T>(IReadOnlyDictionary<string, T> before, IReadOnlyDictionary<string, T> after) =>
        [.. before.Keys.Where(id => !after.ContainsKey(id))];
}

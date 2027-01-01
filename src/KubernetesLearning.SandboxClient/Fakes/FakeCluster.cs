using Google.Protobuf.WellKnownTypes;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

internal sealed class FakeCluster
{
    private readonly OrderedDictionary<string, Entity> entities = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, Edge> edges = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, Entity> upsertedEntities = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, Edge> upsertedEdges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> createdAt = new(StringComparer.Ordinal);
    private readonly List<string> removedEntityIds = [];
    private readonly List<string> removedEdgeIds = [];

    public ulong Revision { get; private set; }

    public Entity Get(string id) => entities[id].Clone();

    public Entity? Find(string id) => entities.GetValueOrDefault(id)?.Clone();

    public Entity? Find(string kind, string @namespace, string name) =>
        entities.Values.FirstOrDefault(entity => entity.Kind == kind && entity.Namespace == @namespace && entity.Name == name)?.Clone();

    public IReadOnlyList<Edge> EdgesFrom(string id) => [.. edges.Values.Where(edge => edge.FromId == id)];

    public IReadOnlyList<Entity> OfKind(string kind) =>
        [.. entities.Values.Where(entity => entity.Kind == kind).OrderBy(entity => entity.Name, StringComparer.Ordinal)];

    public DateTimeOffset CreatedAt(string id) => createdAt[id];

    public void Upsert(Entity entity)
    {
        var copy = entity.Clone();
        entities[copy.Id] = copy;
        upsertedEntities[copy.Id] = copy;
        removedEntityIds.Remove(copy.Id);
    }

    public void Update(string id, Action<Entity> change)
    {
        var entity = Get(id);
        change(entity);
        Upsert(entity);
    }

    public void Remove(string id)
    {
        if (!entities.Remove(id))
        {
            return;
        }

        upsertedEntities.Remove(id);
        createdAt.Remove(id);
        removedEntityIds.Add(id);
        var touching = edges.Values.Where(edge => edge.FromId == id || edge.ToId == id).Select(edge => edge.Id).ToList();
        foreach (var edgeId in touching)
        {
            RemoveEdge(edgeId);
        }
    }

    public void Upsert(Edge edge)
    {
        var copy = edge.Clone();
        edges[copy.Id] = copy;
        upsertedEdges[copy.Id] = copy;
        removedEdgeIds.Remove(copy.Id);
    }

    public void RemoveEdge(string id)
    {
        if (!edges.Remove(id))
        {
            return;
        }

        upsertedEdges.Remove(id);
        removedEdgeIds.Add(id);
    }

    public TopologyDiff? Commit(DateTimeOffset at)
    {
        if (upsertedEntities.Count == 0 && upsertedEdges.Count == 0 && removedEntityIds.Count == 0 && removedEdgeIds.Count == 0)
        {
            return null;
        }

        var diff = new TopologyDiff
        {
            FromRevision = Revision,
            ToRevision = Revision + 1,
            At = Timestamp.FromDateTimeOffset(at),
            UpsertedEntities = { upsertedEntities.Values.Select(entity => entity.Clone()) },
            RemovedEntityIds = { removedEntityIds },
            UpsertedEdges = { upsertedEdges.Values.Select(edge => edge.Clone()) },
            RemovedEdgeIds = { removedEdgeIds },
        };
        foreach (var id in upsertedEntities.Keys)
        {
            createdAt.TryAdd(id, at);
        }

        upsertedEntities.Clear();
        upsertedEdges.Clear();
        removedEntityIds.Clear();
        removedEdgeIds.Clear();
        Revision++;
        return diff;
    }

    public TopologySnapshot Snapshot(DateTimeOffset at) => new()
    {
        Revision = Revision,
        At = Timestamp.FromDateTimeOffset(at),
        Entities = { entities.Values.Select(entity => entity.Clone()) },
        Edges = { edges.Values.Select(edge => edge.Clone()) },
    };
}

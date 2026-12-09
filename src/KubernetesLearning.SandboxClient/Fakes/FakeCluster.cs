using Google.Protobuf.WellKnownTypes;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

/// <summary>
/// The fake's cluster graph. Scripts change it, and <see cref="Commit"/> turns the changes since the last commit
/// into one <see cref="TopologyDiff"/> that moves the revision on by one.
/// </summary>
internal sealed class FakeCluster
{
    private readonly OrderedDictionary<string, Entity> _entities = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, Edge> _edges = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, Entity> _upsertedEntities = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, Edge> _upsertedEdges = new(StringComparer.Ordinal);
    private readonly List<string> _removedEntityIds = [];
    private readonly List<string> _removedEdgeIds = [];

    /// <summary>The revision of the last commit. Zero before the first.</summary>
    public ulong Revision { get; private set; }

    /// <summary>A copy of an entity, to change and upsert again.</summary>
    public Entity Get(string id) => _entities[id].Clone();

    public void Upsert(Entity entity)
    {
        var copy = entity.Clone();
        _entities[copy.Id] = copy;
        _upsertedEntities[copy.Id] = copy;
        _removedEntityIds.Remove(copy.Id);
    }

    public void Update(string id, Action<Entity> change)
    {
        var entity = Get(id);
        change(entity);
        Upsert(entity);
    }

    /// <summary>Removes an entity and every edge that starts or ends at it.</summary>
    public void Remove(string id)
    {
        if (!_entities.Remove(id))
        {
            return;
        }

        _upsertedEntities.Remove(id);
        _removedEntityIds.Add(id);
        var touching = _edges.Values.Where(edge => edge.FromId == id || edge.ToId == id).Select(edge => edge.Id).ToList();
        foreach (var edgeId in touching)
        {
            RemoveEdge(edgeId);
        }
    }

    public void Upsert(Edge edge)
    {
        var copy = edge.Clone();
        _edges[copy.Id] = copy;
        _upsertedEdges[copy.Id] = copy;
        _removedEdgeIds.Remove(copy.Id);
    }

    public void RemoveEdge(string id)
    {
        if (!_edges.Remove(id))
        {
            return;
        }

        _upsertedEdges.Remove(id);
        _removedEdgeIds.Add(id);
    }

    /// <summary>The changes since the last commit as one diff, or null when nothing changed.</summary>
    public TopologyDiff? Commit(DateTimeOffset at)
    {
        if (_upsertedEntities.Count == 0 && _upsertedEdges.Count == 0 && _removedEntityIds.Count == 0 && _removedEdgeIds.Count == 0)
        {
            return null;
        }

        var diff = new TopologyDiff
        {
            FromRevision = Revision,
            ToRevision = Revision + 1,
            At = Timestamp.FromDateTimeOffset(at),
            UpsertedEntities = { _upsertedEntities.Values.Select(entity => entity.Clone()) },
            RemovedEntityIds = { _removedEntityIds },
            UpsertedEdges = { _upsertedEdges.Values.Select(edge => edge.Clone()) },
            RemovedEdgeIds = { _removedEdgeIds },
        };
        _upsertedEntities.Clear();
        _upsertedEdges.Clear();
        _removedEntityIds.Clear();
        _removedEdgeIds.Clear();
        Revision++;
        return diff;
    }

    /// <summary>The whole graph at the last commit's revision.</summary>
    public TopologySnapshot Snapshot(DateTimeOffset at) => new()
    {
        Revision = Revision,
        At = Timestamp.FromDateTimeOffset(at),
        Entities = { _entities.Values.Select(entity => entity.Clone()) },
        Edges = { _edges.Values.Select(edge => edge.Clone()) },
    };
}

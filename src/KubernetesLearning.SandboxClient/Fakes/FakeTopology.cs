using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

/// <summary>Small builders the fake scripts share.</summary>
internal static class FakeTopology
{
    /// <summary>An edge, with its ID built as <c>&lt;type&gt;:&lt;from_id&gt;:&lt;to_id&gt;</c>.</summary>
    public static Edge Edge(EdgeType type, string fromId, string toId, EdgeState state = EdgeState.Ok) => new()
    {
        Id = EdgeId(type, fromId, toId),
        Type = type,
        FromId = fromId,
        ToId = toId,
        State = state,
    };

    public static string EdgeId(EdgeType type, string fromId, string toId) => $"{TypeName(type)}:{fromId}:{toId}";

    public static Fact Fact(string key, string value) => new() { Key = key, Value = value };

    /// <summary>Sets a fact's value, adding it at the end when the entity doesn't have it yet.</summary>
    public static void SetFact(Entity entity, string key, string value)
    {
        foreach (var fact in entity.Facts)
        {
            if (fact.Key == key)
            {
                fact.Value = value;
                return;
            }
        }

        entity.Facts.Add(Fact(key, value));
    }

    public static ClusterEvent Event(string seed, DateTimeOffset at, string involvedId, string reason, string message) => new()
    {
        Id = FakeIds.Uid(seed),
        At = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(at),
        InvolvedId = involvedId,
        Reason = reason,
        Message = message,
        Count = 1,
    };

    private static string TypeName(EdgeType type) => type switch
    {
        EdgeType.Owns => "owns",
        EdgeType.RunsOn => "runs_on",
        EdgeType.RoutesTo => "routes_to",
        EdgeType.Selects => "selects",
        EdgeType.Mounts => "mounts",
        EdgeType.Uses => "uses",
        EdgeType.Unspecified => throw new ArgumentOutOfRangeException(nameof(type), type, "An edge needs a type."),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown edge type."),
    };
}

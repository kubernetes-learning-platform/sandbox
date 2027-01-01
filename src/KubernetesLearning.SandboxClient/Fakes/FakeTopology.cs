using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

internal static class FakeTopology
{
    public static Edge Edge(EdgeType type, string fromId, string toId, EdgeState state = EdgeState.Ok) => new()
    {
        Id = EdgeId(type, fromId, toId),
        Type = type,
        FromId = fromId,
        ToId = toId,
        State = state,
    };

    public static Edge BrokenEdge(EdgeType type, string fromId, string missingTarget) => new()
    {
        Id = EdgeId(type, fromId, missingTarget),
        Type = type,
        FromId = fromId,
        MissingTarget = missingTarget,
        State = EdgeState.Broken,
    };

    public static string EdgeId(EdgeType type, string fromId, string toId) => $"{TypeName(type)}:{fromId}:{toId}";

    public static Fact Fact(string key, string value) => new() { Key = key, Value = value };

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

using System.Text.Json.Serialization;

namespace KubernetesLearning.Harness.Watch;

public sealed record KubeNode(KubeMetadata Metadata, KubeNode.NodeSpec? Spec, KubeNode.NodeStatus? Status) : IKubeObject
{
    public KubeCondition? Ready => Status?.Conditions?.FirstOrDefault(condition => condition.Type == "Ready");

    public sealed record NodeSpec(bool Unschedulable);

    public sealed record NodeStatus(IReadOnlyList<KubeCondition>? Conditions, IReadOnlyList<Address>? Addresses, Info? NodeInfo);

    public sealed record Address(string Type, [property: JsonPropertyName("address")] string? Value);

    public sealed record Info(string? KubeletVersion);
}

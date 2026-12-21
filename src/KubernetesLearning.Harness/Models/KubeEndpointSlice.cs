namespace KubernetesLearning.Harness.Watch;

public sealed record KubeEndpointSlice(KubeMetadata Metadata, IReadOnlyList<KubeEndpointSlice.Endpoint>? Endpoints) : IKubeObject
{
    public const string ServiceNameLabel = "kubernetes.io/service-name";

    public sealed record Endpoint(EndpointConditions? Conditions, Target? TargetRef)
    {
        public bool IsReady => Conditions?.Ready ?? true;
    }

    public sealed record EndpointConditions(bool? Ready);

    public sealed record Target(string? Uid);
}

namespace KubernetesLearning.Harness.Watch;

public sealed record KubeService(KubeMetadata Metadata, KubeService.ServiceSpec? Spec) : IKubeObject
{
    public sealed record ServiceSpec(
        string? Type,
        string? ClusterIP,
        IReadOnlyDictionary<string, string>? Selector,
        IReadOnlyList<ServicePort>? Ports);

    public sealed record ServicePort(int Port, int NodePort, string? Protocol);
}

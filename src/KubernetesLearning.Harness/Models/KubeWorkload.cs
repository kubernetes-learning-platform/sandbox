namespace KubernetesLearning.Harness.Watch;

public sealed record KubeWorkload(
    KubeMetadata Metadata,
    KubeWorkload.WorkloadSpec? Spec,
    KubeWorkload.WorkloadStatus? Status) : IKubeObject
{
    public sealed record WorkloadSpec(uint? Replicas, LabelSelector? Selector, UpdateStrategy? Strategy, PodTemplate? Template);

    public sealed record LabelSelector(IReadOnlyDictionary<string, string>? MatchLabels);

    public sealed record UpdateStrategy(string? Type);

    public sealed record PodTemplate(KubePod.PodSpec? Spec);

    public sealed record WorkloadStatus(
        uint Replicas,
        uint ReadyReplicas,
        uint UpdatedReplicas,
        long ObservedGeneration,
        IReadOnlyList<KubeCondition>? Conditions);
}

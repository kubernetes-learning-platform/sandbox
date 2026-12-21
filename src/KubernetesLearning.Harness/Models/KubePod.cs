namespace KubernetesLearning.Harness.Watch;

public sealed record KubePod(KubeMetadata Metadata, KubePod.PodSpec? Spec, KubePod.PodStatus? Status) : IKubeObject
{
    public sealed record PodSpec(string? NodeName, IReadOnlyList<KubeContainer>? Containers);

    public sealed record PodStatus(
        string? Phase,
        string? Reason,
        string? PodIP,
        IReadOnlyList<KubeCondition>? Conditions,
        IReadOnlyList<ContainerStatus>? InitContainerStatuses,
        IReadOnlyList<ContainerStatus>? ContainerStatuses);

    public sealed record ContainerStatus(bool Ready, uint RestartCount, ContainerState? State, ContainerState? LastState);

    public sealed record ContainerState(Waiting? Waiting, Running? Running, Terminated? Terminated);

    public sealed record Waiting(string? Reason);

    public sealed record Running(DateTimeOffset? StartedAt);

    public sealed record Terminated(string? Reason, int ExitCode);
}

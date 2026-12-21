using KubernetesLearning.Harness.Watch;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Topology;

public static class PodStatusReader
{
    private static readonly HashSet<string> startingReasons = new(StringComparer.Ordinal) { "ContainerCreating", "PodInitializing" };

    public static EntityStatus Read(KubePod pod, bool nodeReady)
    {
        ArgumentNullException.ThrowIfNull(pod);
        var containers = pod.Status?.ContainerStatuses ?? [];
        var initContainers = pod.Status?.InitContainerStatuses ?? [];
        var phase = pod.Status?.Phase ?? "Pending";
        var status = new EntityStatus
        {
            Phase = phase,
            Ready = (uint)containers.Count(container => container.Ready),
            Desired = (uint)(pod.Spec?.Containers?.Count ?? containers.Count),
            Restarts = (uint)containers.Concat(initContainers).Sum(container => container.RestartCount),
        };
        (status.Health, status.Reason) = Judge(pod, phase, initContainers, containers, nodeReady);
        if (status.Health == Health.Unknown)
        {
            status.Ready = 0;
        }

        return status;
    }

    private static (Health Health, string Reason) Judge(
        KubePod pod,
        string phase,
        IReadOnlyList<KubePod.ContainerStatus> initContainers,
        IReadOnlyList<KubePod.ContainerStatus> containers,
        bool nodeReady)
    {
        if (pod.Metadata.DeletionTimestamp is not null)
        {
            return (Health.Terminating, "Terminating");
        }

        if (phase == "Succeeded")
        {
            return (Health.Ok, string.Empty);
        }

        if (phase == "Failed")
        {
            return (Health.Error, pod.Status?.Reason ?? FirstFailure(containers) ?? FirstFailure(initContainers) ?? "Error");
        }

        if (!nodeReady)
        {
            return (Health.Unknown, "NodeNotReady");
        }

        if ((FirstFailure(initContainers) ?? FirstFailure(containers)) is { } failure)
        {
            return (Health.Error, failure);
        }

        if (Condition(pod, "PodScheduled") is { IsTrue: false } unscheduled)
        {
            return (Health.Warning, unscheduled.Reason ?? "Unschedulable");
        }

        if (phase == "Running" && containers.Count > 0 && containers.All(container => container.Ready))
        {
            return (Health.Ok, string.Empty);
        }

        return phase == "Running" && containers.All(container => container.State?.Running is not null)
            ? (LostReadiness(pod, containers) ? Health.Warning : Health.Progressing, "NotReady")
            : (Health.Progressing, WaitingReason(initContainers) ?? WaitingReason(containers) ?? string.Empty);
    }

    private static string? FirstFailure(IReadOnlyList<KubePod.ContainerStatus> containers) =>
        containers.Select(FailureOf).FirstOrDefault(reason => reason is not null);

    private static string? FailureOf(KubePod.ContainerStatus container) => container.State switch
    {
        { Waiting.Reason: { Length: > 0 } reason } when !startingReasons.Contains(reason) => reason,
        { Terminated: { ExitCode: not 0 } ended } => ended.Reason ?? "Error",
        _ => null,
    };

    private static string? WaitingReason(IReadOnlyList<KubePod.ContainerStatus> containers) =>
        containers.Select(container => container.State?.Waiting?.Reason).FirstOrDefault(reason => !string.IsNullOrEmpty(reason));

    private static bool LostReadiness(KubePod pod, IReadOnlyList<KubePod.ContainerStatus> containers) =>
        Condition(pod, "Ready")?.LastTransitionTime > containers.Max(container => container.State?.Running?.StartedAt);

    private static KubeCondition? Condition(KubePod pod, string type) =>
        pod.Status?.Conditions?.FirstOrDefault(condition => condition.Type == type);
}

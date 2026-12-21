using KubernetesLearning.Harness.Watch;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Topology;

public static class WorkloadStatusReader
{
    public static EntityStatus ReadReplicaSet(KubeWorkload replicaSet, bool podsInTrouble)
    {
        ArgumentNullException.ThrowIfNull(replicaSet);
        var status = NewStatus(replicaSet);
        (status.Health, status.Reason) = true switch
        {
            _ when replicaSet.Metadata.DeletionTimestamp is not null => (Health.Terminating, "Terminating"),
            _ when Condition(replicaSet, "ReplicaFailure") is { IsTrue: true } failure => (Health.Error, failure.Reason ?? "ReplicaFailure"),
            _ when status.Ready == status.Desired => (Health.Ok, string.Empty),
            _ => (podsInTrouble ? Health.Warning : Health.Progressing, string.Empty),
        };
        return status;
    }

    public static EntityStatus ReadDeployment(KubeWorkload deployment, bool podsInTrouble)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var status = NewStatus(deployment);
        (status.Health, status.Phase, status.Reason) = true switch
        {
            _ when deployment.Metadata.DeletionTimestamp is not null => (Health.Terminating, "Available", "Terminating"),
            _ when IsSettled(deployment, status) => (Health.Ok, "Available", string.Empty),
            _ when Condition(deployment, "Progressing") is { IsTrue: false } stalled => (Health.Error, "Unavailable", stalled.Reason ?? "Stalled"),
            _ when podsInTrouble => (Health.Warning, "Unavailable", UnavailableReason(deployment)),
            _ => (Health.Progressing, "Progressing", string.Empty),
        };
        return status;
    }

    private static EntityStatus NewStatus(KubeWorkload workload) => new()
    {
        Ready = workload.Status?.ReadyReplicas ?? 0,
        Desired = workload.Spec?.Replicas ?? 1,
    };

    private static bool IsSettled(KubeWorkload deployment, EntityStatus status) =>
        deployment.Status is { } reported
        && reported.ObservedGeneration >= deployment.Metadata.Generation
        && reported.UpdatedReplicas == status.Desired
        && reported.Replicas == status.Desired
        && reported.ReadyReplicas == status.Desired;

    private static string UnavailableReason(KubeWorkload deployment) =>
        Condition(deployment, "Available") is { IsTrue: false, Reason: { Length: > 0 } reason } ? reason : "PodsNotReady";

    private static KubeCondition? Condition(KubeWorkload workload, string type) =>
        workload.Status?.Conditions?.FirstOrDefault(condition => condition.Type == type);
}

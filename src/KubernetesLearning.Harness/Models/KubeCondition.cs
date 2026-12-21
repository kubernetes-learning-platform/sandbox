namespace KubernetesLearning.Harness.Watch;

public sealed record KubeCondition(string Type, string Status, string? Reason, DateTimeOffset? LastTransitionTime)
{
    public bool IsTrue => Status == "True";
}

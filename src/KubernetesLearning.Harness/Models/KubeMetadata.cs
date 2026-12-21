namespace KubernetesLearning.Harness.Watch;

public sealed record KubeMetadata(
    string Uid,
    string Name,
    string? Namespace,
    long Generation,
    DateTimeOffset? CreationTimestamp,
    DateTimeOffset? DeletionTimestamp,
    IReadOnlyDictionary<string, string>? Labels,
    IReadOnlyList<KubeMetadata.Owner>? OwnerReferences)
{
    public sealed record Owner(string Uid);
}

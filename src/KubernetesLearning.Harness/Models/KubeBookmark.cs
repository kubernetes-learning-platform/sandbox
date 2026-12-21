namespace KubernetesLearning.Harness.Watch;

public sealed record KubeBookmark(KubeBookmark.BookmarkMetadata? Metadata)
{
    public bool EndsInitialList => Metadata?.Annotations?.GetValueOrDefault("k8s.io/initial-events-end") == "true";

    public sealed record BookmarkMetadata(IReadOnlyDictionary<string, string>? Annotations);
}

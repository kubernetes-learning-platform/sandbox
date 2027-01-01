namespace KubernetesLearning.Harness.Watch;

public sealed record KubeIngress(KubeMetadata Metadata, KubeIngress.IngressSpec? Spec) : IKubeObject
{
    public IEnumerable<IngressPath> Paths => (Spec?.Rules ?? []).SelectMany(rule => rule.Http?.Paths ?? []);

    public IEnumerable<string> ServiceNames => Paths
        .Select(path => path.Backend)
        .Prepend(Spec?.DefaultBackend)
        .Select(backend => backend?.Service?.Name)
        .OfType<string>()
        .Distinct(StringComparer.Ordinal);

    public sealed record IngressSpec(string? IngressClassName, Backend? DefaultBackend, IReadOnlyList<Rule>? Rules);

    public sealed record Rule(string? Host, HttpRule? Http);

    public sealed record HttpRule(IReadOnlyList<IngressPath>? Paths);

    public sealed record IngressPath(string? Path, Backend? Backend);

    public sealed record Backend(ServiceBackend? Service);

    public sealed record ServiceBackend(string? Name);
}

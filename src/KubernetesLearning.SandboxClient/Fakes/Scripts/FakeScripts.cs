using System.Collections.Frozen;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal static class FakeScripts
{
    private static readonly FrozenDictionary<string, Func<string, IFakeScript>> scripts =
        new Dictionary<string, Func<string, IFakeScript>>(StringComparer.OrdinalIgnoreCase)
        {
            ["steady"] = sandboxId => new SteadyScript(sandboxId),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Names { get; } = [.. scripts.Keys.Order(StringComparer.Ordinal)];

    public static IFakeScript? Create(string name, string sandboxId) =>
        scripts.TryGetValue(name, out var create) ? create(sandboxId) : null;
}

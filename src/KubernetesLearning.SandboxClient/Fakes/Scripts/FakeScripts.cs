using System.Collections.Frozen;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

/// <summary>The scripts <c>Sandbox__FakeScript</c> can name.</summary>
internal static class FakeScripts
{
    private static readonly FrozenDictionary<string, Func<string, IFakeScript>> _scripts =
        new Dictionary<string, Func<string, IFakeScript>>(StringComparer.OrdinalIgnoreCase)
        {
            ["steady"] = sandboxId => new SteadyScript(sandboxId),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Names { get; } = [.. _scripts.Keys.Order(StringComparer.Ordinal)];

    public static IFakeScript? Create(string name, string sandboxId) =>
        _scripts.TryGetValue(name, out var create) ? create(sandboxId) : null;
}

using System.Reflection;

namespace KubernetesLearning.Harness.Diagnostics;

public static class HarnessVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var version = typeof(HarnessVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var metadata = version.IndexOf('+', StringComparison.Ordinal);
        return metadata < 0 ? version : version[..metadata];
    }
}

using System.Reflection;

namespace KubernetesLearning.EnvManager.Diagnostics;

public static class EnvManagerVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var version = typeof(EnvManagerVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var metadata = version.IndexOf('+', StringComparison.Ordinal);
        return metadata < 0 ? version : version[..metadata];
    }
}

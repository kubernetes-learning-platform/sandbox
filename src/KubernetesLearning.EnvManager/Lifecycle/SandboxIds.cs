using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace KubernetesLearning.EnvManager.Lifecycle;

public static class SandboxIds
{
    public const int Length = 12;

    public static string New() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(Length / 2));

    public static bool IsValid([NotNullWhen(true)] string? value) =>
        value is { Length: Length } && value.All(char.IsAsciiHexDigitLower);
}

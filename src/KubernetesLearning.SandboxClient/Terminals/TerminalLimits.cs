using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Terminals;

public static class TerminalLimits
{
    public const int MaxOpen = 6;

    internal static Error Reached => new() { Code = ErrorCode.Conflict, Message = $"{MaxOpen} terminals are open already. Close one first." };
}

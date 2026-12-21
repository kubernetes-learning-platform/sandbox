using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Terminals;

internal static class TerminalSize
{
    public static Error? Check(uint cols, uint rows) =>
        cols is > 0 and <= ushort.MaxValue && rows is > 0 and <= ushort.MaxValue
            ? null
            : new Error { Code = ErrorCode.InvalidArgument, Message = $"A terminal needs 1 to {ushort.MaxValue} columns and rows." };
}

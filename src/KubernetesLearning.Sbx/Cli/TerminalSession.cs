using System.Runtime.InteropServices;
using Google.Protobuf;
using KubernetesLearning.SandboxClient;
using KubernetesLearning.Sbx.Native;
using KubernetesLearning.V1;
using Microsoft.Win32.SafeHandles;

namespace KubernetesLearning.Sbx.Cli;

public static class TerminalSession
{
    private const int InputChunkBytes = 4096;
    private const uint DefaultCols = 80;
    private const uint DefaultRows = 24;

    public static async Task<int> RunAsync(ISandboxSession session, Target target, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(error);
        var (cols, rows) = Size();
        var opened = await session.OpenTerminalAsync(target, cols, rows, cancellationToken);
        if (opened.Terminal is not { } terminal)
        {
            await error.WriteLineAsync($"sbx: {opened.Error?.Code}: {opened.Error?.Message}");
            return SbxCli.Failure;
        }

        using var raw = new RawTerminal();
        using var resized = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGWINCH, _ => Resize(terminal));
        _ = Task.Run(() => SendInputAsync(terminal, error, cancellationToken), cancellationToken);
        await using var screen = Console.OpenStandardOutput();
        await foreach (var data in terminal.Output.WithCancellation(cancellationToken))
        {
            await screen.WriteAsync(data.Memory, cancellationToken);
            await screen.FlushAsync(cancellationToken);
        }

        return terminal.ExitCode ?? SbxCli.Failure;
    }

    private static (uint Cols, uint Rows) Size() =>
        Console.IsOutputRedirected ? (DefaultCols, DefaultRows) : ((uint)Console.WindowWidth, (uint)Console.WindowHeight);

    private static void Resize(ISandboxTerminal terminal)
    {
        var (cols, rows) = Size();
        _ = terminal.ResizeAsync(cols, rows);
    }

    private static async Task SendInputAsync(ISandboxTerminal terminal, TextWriter error, CancellationToken cancellationToken)
    {
        using var standardInput = new SafeFileHandle(0, ownsHandle: false);
        await using var keys = new FileStream(standardInput, FileAccess.Read, bufferSize: 0);
        var buffer = new byte[InputChunkBytes];
        int read;
        while ((read = await keys.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (await terminal.WriteAsync(ByteString.CopyFrom(buffer, 0, read), cancellationToken) is { Code: not ErrorCode.NotFound } refused)
            {
                await error.WriteAsync($"sbx: {refused.Message}\r\n");
            }
        }
    }
}

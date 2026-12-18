using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Google.Protobuf;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Processes;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.V1;
using Duration = Google.Protobuf.WellKnownTypes.Duration;

namespace KubernetesLearning.Harness.Handlers;

public sealed class ExecHandler(IReadOnlyList<string> nodes, TimeProvider time)
{
    public const int ChunkBytes = 16 * 1024;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromHours(1);

    private static readonly TimeSpan drainLimit = TimeSpan.FromSeconds(2);

    public async Task RunAsync(ExecRequest request, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connection);
        var started = time.GetTimestamp();

        if (request.Target is null || request.Target.MachineCase == Target.MachineOneofCase.None)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                "The command has no target.", retryable: false);
            return;
        }

        var onNode = request.Target.MachineCase == Target.MachineOneofCase.Node;
        if (onNode && !nodes.Contains(request.Target.Node))
        {
            await SendFailureAsync(connection, request, started, ErrorCode.NotFound,
                $"There is no node named '{request.Target.Node}'.", retryable: false);
            return;
        }

        if (request.Argv.Count == 0 || string.IsNullOrEmpty(request.Argv[0]))
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                "The command is empty.", retryable: false);
            return;
        }

        if (request.Argv.Any(argument => argument.Contains('\0', StringComparison.Ordinal)))
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                "The command contains a NUL character.", retryable: false);
            return;
        }

        if (!TryGetTimeout(request.Timeout, out var timeout))
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                string.Create(CultureInfo.InvariantCulture, $"The timeout must be more than 0 and at most {MaxTimeout.TotalMinutes:0} minutes."),
                retryable: false);
            return;
        }

        SshCommand? nodeCommand;
        try
        {
            nodeCommand = onNode ? new SshCommand(request.Target.Node, request.Argv) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error($"exec {request.RequestId}: couldn't create ssh's log file: {exception.Message}");
            await SendFailureAsync(connection, request, started, ErrorCode.Internal,
                "The harness couldn't prepare the command.", retryable: true);
            return;
        }

        using var ssh = nodeCommand;
        var argv = ssh?.Argv ?? request.Argv;
        if (ChildProcess.Prepare(argv) is not { } info)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                $"Couldn't find {argv[0]}.", retryable: false);
            return;
        }

        if (connection.Closed.IsCancellationRequested)
        {
            Log.Info($"exec {request.RequestId}: not started because the connection closed");
            return;
        }

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or ArgumentException or InvalidOperationException)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                $"Couldn't start {argv[0]}.", retryable: false);
            return;
        }

        Log.Info($"exec {request.RequestId}: started {request.Argv[0]} on {(onNode ? request.Target.Node : "the workstation")}");
        try
        {
            await SuperviseAsync(process, ssh, request, connection, timeout, started);
        }
        catch (Exception exception)
        {
            ChildProcess.Kill(process);
            Log.Error($"exec {request.RequestId}: failed: {exception}");
            await SendFailureAsync(connection, request, started, ErrorCode.Internal,
                "The harness failed while running the command.", retryable: true);
        }
    }

    private async Task SuperviseAsync(
        Process process,
        SshCommand? ssh,
        ExecRequest request,
        HarnessConnection connection,
        TimeSpan timeout,
        long started)
    {
        using var timeoutSource = new CancellationTokenSource(timeout, time);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token, connection.Closed);
        using var pumpsStopping = new CancellationTokenSource();

        var output = process.StandardOutput.BaseStream;
        var errors = process.StandardError.BaseStream;
        var pumps = Task.WhenAll(
            PumpAsync(output, OutputStream.Stdout, request.RequestId, connection, pumpsStopping.Token),
            PumpAsync(errors, OutputStream.Stderr, request.RequestId, connection, pumpsStopping.Token));
        _ = WriteStdinAsync(process.StandardInput.BaseStream, request.Stdin);

        var killed = false;
        try
        {
            await process.WaitForExitAsync(stopping.Token);
        }
        catch (OperationCanceledException)
        {
            killed = true;
            ChildProcess.Kill(process);
        }

        try
        {
            await pumps.WaitAsync(drainLimit, time);
        }
        catch (TimeoutException)
        {
            Log.Warn($"exec {request.RequestId}: output still open {drainLimit.TotalSeconds:0} s after exit");
        }

        await pumpsStopping.CancelAsync();
        await pumps;
        await output.DisposeAsync();
        await errors.DisposeAsync();

        if (connection.Closed.IsCancellationRequested)
        {
            Log.Info($"exec {request.RequestId}: killed because the connection closed");
            return;
        }

        if (killed)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.Unavailable,
                string.Create(CultureInfo.InvariantCulture, $"The command didn't finish within {timeout.TotalSeconds:0.###} s."),
                retryable: true);
            return;
        }

        if (ssh?.ConnectionFailure(process.ExitCode) is { } failure)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.Unavailable, failure, retryable: true);
            return;
        }

        Log.Info($"exec {request.RequestId}: exited with {process.ExitCode}");
        await connection.SendAsync(new HarnessFrame
        {
            ExecExit = new ExecExit
            {
                RequestId = request.RequestId,
                ExitCode = process.ExitCode,
                Duration = Duration.FromTimeSpan(time.GetElapsedTime(started)),
            },
        });
    }

    private static bool TryGetTimeout(Duration? requested, out TimeSpan timeout)
    {
        timeout = DefaultTimeout;
        if (requested is null)
        {
            return true;
        }

        TimeSpan value;
        try
        {
            value = requested.ToTimeSpan();
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (value <= TimeSpan.Zero || value > MaxTimeout)
        {
            return false;
        }

        timeout = value;
        return true;
    }

    private static async Task PumpAsync(
        Stream output,
        OutputStream stream,
        string requestId,
        HarnessConnection connection,
        CancellationToken stopping)
    {
        var buffer = new byte[ChunkBytes];
        try
        {
            int read;
            while ((read = await output.ReadAsync(buffer, stopping)) > 0)
            {
                if (stopping.IsCancellationRequested)
                {
                    return;
                }

                var sent = await connection.SendAsync(
                    new HarnessFrame
                    {
                        ExecOutput = new ExecOutput
                        {
                            RequestId = requestId,
                            Stream = stream,
                            Data = ByteString.CopyFrom(buffer, 0, read),
                        },
                    },
                    stopping);
                if (!sent)
                {
                    return;
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }

    private static async Task WriteStdinAsync(Stream input, ByteString stdin)
    {
        try
        {
            if (!stdin.IsEmpty)
            {
                await input.WriteAsync(stdin.Memory);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        finally
        {
            try
            {
                await input.DisposeAsync();
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task SendFailureAsync(
        HarnessConnection connection,
        ExecRequest request,
        long started,
        ErrorCode code,
        string message,
        bool retryable)
    {
        Log.Info($"exec {request.RequestId}: {message}");
        await connection.SendAsync(new HarnessFrame
        {
            ExecExit = new ExecExit
            {
                RequestId = request.RequestId,
                Duration = Duration.FromTimeSpan(time.GetElapsedTime(started)),
                Error = new Error { Code = code, Message = message, Retryable = retryable },
            },
        });
    }
}

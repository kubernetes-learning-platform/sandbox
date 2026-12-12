using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Google.Protobuf;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.V1;
using Duration = Google.Protobuf.WellKnownTypes.Duration;

namespace KubernetesLearning.Harness.Handlers;

public sealed class ExecHandler(TimeProvider time)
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

        if (request.Target.MachineCase == Target.MachineOneofCase.Node)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.Unavailable,
                "Commands on cluster nodes aren't supported yet.", retryable: false);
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

        var info = StartInfo(request);
        info.Environment.TryGetValue("PATH", out var path);
        if (ResolveProgram(request.Argv[0], info.WorkingDirectory, path) is not { } program)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                $"Couldn't find {request.Argv[0]}.", retryable: false);
            return;
        }

        if (connection.Closed.IsCancellationRequested)
        {
            Log.Info($"exec {request.RequestId}: not started because the connection closed");
            return;
        }

        info.FileName = program;
        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or ArgumentException or InvalidOperationException)
        {
            await SendFailureAsync(connection, request, started, ErrorCode.InvalidArgument,
                $"Couldn't start {request.Argv[0]}.", retryable: false);
            return;
        }

        Log.Info($"exec {request.RequestId}: started {program}");
        try
        {
            await SuperviseAsync(process, request, connection, timeout, started);
        }
        catch (Exception exception)
        {
            Kill(process);
            Log.Error($"exec {request.RequestId}: failed: {exception}");
            await SendFailureAsync(connection, request, started, ErrorCode.Internal,
                "The harness failed while running the command.", retryable: true);
        }
    }

    private async Task SuperviseAsync(
        Process process,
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
            Kill(process);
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

    private static ProcessStartInfo StartInfo(ExecRequest request)
    {
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in request.Argv.Skip(1))
        {
            info.ArgumentList.Add(argument);
        }

        var home = Environment.GetEnvironmentVariable("HOME");
        info.WorkingDirectory = !string.IsNullOrEmpty(home) && Directory.Exists(home)
            ? home
            : Environment.CurrentDirectory;

        foreach (var key in info.Environment.Keys
            .Where(key => key.StartsWith(HarnessSettings.KeyPrefix, StringComparison.Ordinal))
            .ToList())
        {
            info.Environment.Remove(key);
        }

        return info;
    }

    private static string? ResolveProgram(string program, string workingDirectory, string? path)
    {
        if (program.Contains('/', StringComparison.Ordinal))
        {
            var full = Path.GetFullPath(program, workingDirectory);
            return File.Exists(full) ? full : null;
        }

        foreach (var directory in (path ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathRooted(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, program);
            if (File.Exists(candidate) && IsExecutable(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsExecutable(string file) =>
        OperatingSystem.IsWindows()
        || (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;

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

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(drainLimit);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or AggregateException)
        {
            if (exception is AggregateException)
            {
                Log.Warn($"couldn't kill every process of {process.Id}: {exception.Message}");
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

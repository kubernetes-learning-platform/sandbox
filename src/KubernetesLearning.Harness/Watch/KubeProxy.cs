using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Processes;
using KubernetesLearning.Shared;

namespace KubernetesLearning.Harness.Watch;

public sealed class KubeProxy : IDisposable
{
    private static readonly TimeSpan restartPause = TimeSpan.FromSeconds(2);

    private readonly string folder = Directory.CreateTempSubdirectory("kubelab-kube-").FullName;
    private readonly string socketPath;
    private readonly TimeProvider time;
    private volatile TaskCompletionSource serving = NewSignal();

    public KubeProxy(TimeProvider time)
    {
        this.time = time;
        socketPath = Path.Combine(folder, "api.sock");
        Client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = (_, cancellationToken) => ConnectAsync(cancellationToken),
        })
        {
            BaseAddress = new Uri("http://localhost/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public HttpClient Client { get; }

    public async Task RunAsync(CancellationToken cancellationToken) =>
        await Attempt.UnlessCancelledAsync(
            async () =>
            {
                while (true)
                {
                    Log.Warn($"kubectl proxy stopped: {await ServeAsync(cancellationToken)}");
                    await Task.Delay(restartPause, time, cancellationToken);
                }
            },
            cancellationToken);

    public void Dispose()
    {
        Client.Dispose();
        if (Attempt.Run<IOException, UnauthorizedAccessException>(() => Directory.Delete(folder, recursive: true)) is { } failure)
        {
            Log.Warn($"couldn't delete {folder}: {failure.Message}");
        }
    }

    private async Task<string> ServeAsync(CancellationToken cancellationToken)
    {
        if (ChildProcess.Prepare(["kubectl", "proxy", $"--unix-socket={socketPath}"]) is not { } info)
        {
            return "kubectl isn't on the PATH";
        }

        using var process = new Process { StartInfo = info };
        var started = serving;
        string? lastError = null;
        process.OutputDataReceived += (_, line) =>
        {
            if (line.Data is not null)
            {
                started.TrySetResult();
            }
        };
        process.ErrorDataReceived += (_, line) => lastError = string.IsNullOrWhiteSpace(line.Data) ? lastError : line.Data;
        if (Attempt.Run<Win32Exception>(() => process.Start()) is { } failure)
        {
            return failure.Message;
        }

        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!await Attempt.UnlessCancelledAsync(() => process.WaitForExitAsync(cancellationToken), cancellationToken))
        {
            ChildProcess.Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
        }

        serving = NewSignal();
        return $"{lastError ?? "no reason given"} (exit code {process.ExitCode})";
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async ValueTask<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        await serving.Task.WaitAsync(cancellationToken);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

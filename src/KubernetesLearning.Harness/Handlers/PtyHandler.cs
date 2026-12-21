using System.ComponentModel;
using Google.Protobuf;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Processes;
using KubernetesLearning.Harness.Terminals;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Handlers;

public sealed class PtyHandler(TimeProvider time) : IDisposable
{
    private const int NotStarted = 127;

    private static readonly string[] shell = ["sudo", "-n", "-u", "learner", "-i"];
    private static readonly string[] environment = ["TERM=xterm-256color", "LANG=C.UTF-8"];

    private readonly CurrentConnection current = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock gate = new();
    private Terminal? terminal;

    public void Attach(HarnessConnection connection) => current.Attach(connection);

    public async Task OpenAsync(PtyOpen request, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connection);
        PtyProcess? process = null;
        var failure = Attempt.Run<Win32Exception, PlatformNotSupportedException>(() => process = Start(request));
        if (process is null)
        {
            var reason = failure?.Message ?? $"{shell[0]} isn't on the PATH";
            Log.Error($"terminal {request.PtyId}: couldn't start: {reason}");
            await connection.SendAsync(new HarnessFrame
            {
                PtyOutput = new PtyOutput { PtyId = request.PtyId, Data = ByteString.CopyFromUtf8($"The terminal couldn't start: {reason}.\r\n") },
            });
            await connection.SendAsync(Closed(request.PtyId, NotStarted));
            return;
        }

        var opened = new Terminal(request.PtyId, process, current, time, stopping.Token);
        _ = opened.Finished.ContinueWith(_ => opened.Dispose(), TaskScheduler.Default);
        lock (gate)
        {
            terminal?.HangUp();
            terminal = opened;
        }

        Log.Info($"terminal {request.PtyId}: opened");
    }

    public async Task WriteAsync(PtyInput input, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Find(input.PtyId) is { } open)
        {
            open.Write(input.Data);
            return;
        }

        await RefuseAsync(input.PtyId, connection);
    }

    public async Task ResizeAsync(PtyResize size, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(size);
        if (Find(size.PtyId) is { } open)
        {
            open.Resize(Clamp(size.Cols), Clamp(size.Rows));
            return;
        }

        await RefuseAsync(size.PtyId, connection);
    }

    public async Task StopAsync(TimeSpan limit)
    {
        await stopping.CancelAsync();
        Task finished;
        lock (gate)
        {
            finished = terminal?.Finished ?? Task.CompletedTask;
        }

        if (await Attempt.RunAsync<TimeoutException>(() => finished.WaitAsync(limit, time)) is not null)
        {
            Log.Warn($"the terminal is still open after {limit.TotalSeconds:0} s");
        }
    }

    public void Dispose() => stopping.Dispose();

    private static PtyProcess? Start(PtyOpen request) =>
        ChildProcess.Prepare(shell) is { } info
            ? PtyProcess.Start(info.FileName, shell, environment, Clamp(request.Cols), Clamp(request.Rows))
            : null;

    private static async Task RefuseAsync(string id, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.SendAsync(Closed(id, Terminal.HungUp));
    }

    private static HarnessFrame Closed(string id, int exitCode) =>
        new() { PtyClosed = new PtyClosed { PtyId = id, ExitCode = exitCode } };

    private static ushort Clamp(uint size) => (ushort)Math.Clamp(size, 1, ushort.MaxValue);

    private Terminal? Find(string id)
    {
        lock (gate)
        {
            return terminal is { } open && open.Id == id && !open.Finished.IsCompleted ? open : null;
        }
    }
}

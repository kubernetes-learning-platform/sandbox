using System.ComponentModel;
using Google.Protobuf;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Processes;
using KubernetesLearning.Harness.Terminals;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Handlers;

public sealed class PtyHandler(IReadOnlyList<string> nodes, TimeProvider time) : IDisposable
{
    public const int MaxOpen = 6;

    private const int NotStarted = 127;

    private static readonly string[] shell = ["sudo", "-n", "-u", "learner", "-i"];
    private static readonly string[] environment = ["TERM=xterm-256color", "LANG=C.UTF-8"];

    private readonly CurrentConnection current = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock gate = new();
    private readonly Dictionary<string, Terminal> terminals = new(StringComparer.Ordinal);

    public void Attach(HarnessConnection connection) => current.Attach(connection);

    public async Task OpenAsync(PtyOpen request, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connection);
        if (Find(request.PtyId) is not null)
        {
            Log.Info($"terminal {request.PtyId}: already open, so it carries on");
            return;
        }

        if (Refusal(request.Target) is { } refusal)
        {
            await FailAsync(request.PtyId, refusal, connection);
            return;
        }

        PtyProcess? process = null;
        var failure = Attempt.Run<Win32Exception, PlatformNotSupportedException>(() => process = Start(request));
        if (process is null)
        {
            await FailAsync(request.PtyId, failure?.Message ?? $"{shell[0]} isn't on the PATH", connection);
            return;
        }

        var opened = new Terminal(request.PtyId, process, current, time, stopping.Token);
        lock (gate)
        {
            terminals[opened.Id] = opened;
        }

        _ = opened.Finished.ContinueWith(_ => Forget(opened), TaskScheduler.Default);
        Log.Info($"terminal {request.PtyId}: opened on {(IsNode(request.Target) ? request.Target.Node : "the workstation")}");
    }

    public async Task CloseAsync(PtyClose request, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PtyId.Length == 0)
        {
            HangUpAll();
            return;
        }

        if (Find(request.PtyId) is { } open)
        {
            open.HangUp();
            return;
        }

        await RefuseAsync(request.PtyId, connection);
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
            finished = Task.WhenAll(terminals.Values.Select(terminal => terminal.Finished));
        }

        if (await Attempt.RunAsync<TimeoutException>(() => finished.WaitAsync(limit, time)) is not null)
        {
            Log.Warn($"a terminal is still open after {limit.TotalSeconds:0} s");
        }
    }

    public void Dispose() => stopping.Dispose();

    private static PtyProcess? Start(PtyOpen request)
    {
        string[] command = IsNode(request.Target) ? [.. shell, "ssh", request.Target.Node] : shell;
        return ChildProcess.Prepare(command) is { } info
            ? PtyProcess.Start(info.FileName, command, environment, Clamp(request.Cols), Clamp(request.Rows))
            : null;
    }

    private static bool IsNode(Target? target) => target is { MachineCase: Target.MachineOneofCase.Node };

    private static async Task FailAsync(string id, string reason, HarnessConnection connection)
    {
        Log.Error($"terminal {id}: couldn't start: {reason}");
        await connection.SendAsync(new HarnessFrame
        {
            PtyOutput = new PtyOutput { PtyId = id, Data = ByteString.CopyFromUtf8($"The terminal couldn't start: {reason}.\r\n") },
        });
        await connection.SendAsync(Closed(id, NotStarted));
    }

    private static async Task RefuseAsync(string id, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.SendAsync(Closed(id, Terminal.HungUp));
    }

    private static HarnessFrame Closed(string id, int exitCode) =>
        new() { PtyClosed = new PtyClosed { PtyId = id, ExitCode = exitCode } };

    private static ushort Clamp(uint size) => (ushort)Math.Clamp(size, 1, ushort.MaxValue);

    private string? Refusal(Target? target)
    {
        if (IsNode(target) && !nodes.Contains(target!.Node))
        {
            return $"there is no node named '{target.Node}'";
        }

        lock (gate)
        {
            return terminals.Values.Count(terminal => terminal.IsOpen) < MaxOpen ? null : $"{MaxOpen} terminals are open already";
        }
    }

    private Terminal? Find(string id)
    {
        lock (gate)
        {
            return terminals.GetValueOrDefault(id) is { IsOpen: true } open ? open : null;
        }
    }

    private void HangUpAll()
    {
        lock (gate)
        {
            foreach (var terminal in terminals.Values)
            {
                terminal.HangUp();
            }
        }
    }

    private void Forget(Terminal terminal)
    {
        lock (gate)
        {
            if (terminals.GetValueOrDefault(terminal.Id) == terminal)
            {
                terminals.Remove(terminal.Id);
            }
        }

        terminal.Dispose();
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Processes;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Cluster;

public sealed class ClusterBootstrap(IReadOnlyList<string> nodes, string readyFile, TimeProvider time)
{
    public const string ReadyFileName = ".cluster-ready";

    public static readonly TimeSpan BootTimeout = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan pollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan pollTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan sshTimeout = TimeSpan.FromSeconds(1);

    private const int SshPort = 22;

    private static readonly ClusterPhase[] order =
        [ClusterPhase.Booting, ClusterPhase.NodesUp, ClusterPhase.ControlPlaneReady, ClusterPhase.Ready, ClusterPhase.Failed];

    private static readonly string[] getNodes =
    [
        "kubectl", "get", "nodes", "--request-timeout=5s", "--output",
        """jsonpath={range .items[*]}{.metadata.name} {.status.conditions[?(@.type=="Ready")].status}{"\n"}{end}""",
    ];

    private readonly TaskCompletionSource<bool> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? lastProblem;

    public event EventHandler? StatusChanged;

    public ClusterStatus? Status { get; private set; }

    public Task<bool> Ready => finished.Task;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (nodes.Count == 0)
        {
            return;
        }

        if (File.Exists(readyFile))
        {
            Report(ClusterPhase.Ready, "The cluster was already up when the harness started.");
            return;
        }

        Report(ClusterPhase.Booting, "The nodes are starting.");
        await Attempt.UnlessCancelledAsync(() => PollAsync(cancellationToken), cancellationToken);
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        IReadOnlyCollection<string>? ready = null;
        while (time.GetElapsedTime(started) < BootTimeout)
        {
            if (Status?.Phase == ClusterPhase.Booting && await AllNodesAnswerAsync(cancellationToken))
            {
                Report(ClusterPhase.NodesUp, "Every node runs. The control plane is starting.");
            }

            ready = await ReadyNodesAsync(cancellationToken) ?? ready;
            if (ready is not null && nodes.All(ready.Contains))
            {
                RememberReady();
                Report(ClusterPhase.Ready, $"{string.Join(", ", nodes)} are Ready.");
                return;
            }

            if (ready?.Contains(nodes[0]) == true)
            {
                Report(ClusterPhase.ControlPlaneReady, $"{nodes[0]} is Ready. The workers are joining.");
            }

            await Task.Delay(pollInterval, time, cancellationToken);
        }

        var limit = string.Create(CultureInfo.InvariantCulture, $"{BootTimeout.TotalMinutes:0} minutes");
        Report(ClusterPhase.Failed, ready is null
            ? $"Couldn't list the cluster's nodes within {limit}."
            : $"Not Ready after {limit}: {string.Join(", ", nodes.Where(node => !ready.Contains(node)))}.");
    }

    private void Report(ClusterPhase phase, string message)
    {
        if (Status is { } status && Array.IndexOf(order, phase) <= Array.IndexOf(order, status.Phase))
        {
            return;
        }

        Log.Info($"cluster {phase}: {message}");
        Status = new ClusterStatus { Phase = phase, Message = message };
        StatusChanged?.Invoke(this, EventArgs.Empty);
        if (phase is ClusterPhase.Ready or ClusterPhase.Failed)
        {
            finished.TrySetResult(phase == ClusterPhase.Ready);
        }
    }

    private async Task<bool> AllNodesAnswerAsync(CancellationToken cancellationToken)
    {
        var answers = await Task.WhenAll(nodes.Select(node => AnswersAsync(node, cancellationToken)));
        return answers.All(answered => answered);
    }

    private async Task<bool> AnswersAsync(string node, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var limit = new CancellationTokenSource(sshTimeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        var failure = await Attempt.RunAsync<SocketException, OperationCanceledException>(
            () => client.ConnectAsync(node, SshPort, either.Token).AsTask());
        cancellationToken.ThrowIfCancellationRequested();
        return failure is null;
    }

    private void RememberReady()
    {
        if (Attempt.Run<IOException, UnauthorizedAccessException>(() => File.WriteAllText(readyFile, string.Empty)) is { } failure)
        {
            Log.Warn($"couldn't write {readyFile}: {failure.Message}");
        }
    }

    private async Task<IReadOnlyCollection<string>?> ReadyNodesAsync(CancellationToken cancellationToken)
    {
        if (ChildProcess.Prepare(getNodes) is not { } info)
        {
            LogProblem("kubectl isn't on the PATH");
            return null;
        }

        using var process = new Process { StartInfo = info };
        using var limit = new CancellationTokenSource(pollTimeout, time);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        var output = string.Empty;
        var errors = string.Empty;
        var failure = await Attempt.RunAsync<OperationCanceledException, Win32Exception, IOException>(async () =>
        {
            process.Start();
            process.StandardInput.Close();
            var reading = Task.WhenAll(
                process.StandardOutput.ReadToEndAsync(stopping.Token),
                process.StandardError.ReadToEndAsync(stopping.Token));
            await Task.WhenAll(reading, process.WaitForExitAsync(stopping.Token));
            (output, errors) = ((await reading)[0], (await reading)[1]);
        });
        if (failure is OperationCanceledException)
        {
            ChildProcess.Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
            LogProblem($"kubectl didn't finish within {pollTimeout.TotalSeconds:0} s");
            return null;
        }

        if (failure is null && process.ExitCode == 0)
        {
            return ParseReady(output);
        }

        LogProblem(failure?.Message
            ?? errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault()
            ?? $"kubectl exited with {process.ExitCode}");
        return null;
    }

    private void LogProblem(string problem)
    {
        if (problem != lastProblem)
        {
            lastProblem = problem;
            Log.Warn($"can't list the cluster's nodes yet: {problem}");
        }
    }

    private static HashSet<string> ParseReady(string output) =>
        [.. output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' '))
            .Where(parts => parts is [_, "True"])
            .Select(parts => parts[0])];
}

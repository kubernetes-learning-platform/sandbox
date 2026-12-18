using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Processes;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Cluster;

public sealed class ClusterBootstrap(IReadOnlyList<string> nodes, string readyFile, TimeProvider time)
{
    public const string ReadyFileName = ".cluster-ready";

    public static readonly TimeSpan BootTimeout = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan pollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan pollTimeout = TimeSpan.FromSeconds(10);

    private static readonly string[] getNodes =
    [
        "kubectl", "get", "nodes", "--request-timeout=5s", "--output",
        """jsonpath={range .items[*]}{.metadata.name} {.status.conditions[?(@.type=="Ready")].status}{"\n"}{end}""",
    ];

    private readonly TaskCompletionSource<ClusterStatus> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? lastProblem;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (nodes.Count == 0)
        {
            return;
        }

        if (File.Exists(readyFile))
        {
            Finish(ClusterPhase.Ready, "The cluster was already up when the harness started.");
            return;
        }

        await Attempt.UnlessCancelledAsync(() => PollAsync(cancellationToken), cancellationToken);
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        IReadOnlyCollection<string>? ready = null;
        while (time.GetElapsedTime(started) < BootTimeout)
        {
            ready = await ReadyNodesAsync(cancellationToken) ?? ready;
            if (ready is not null && nodes.All(ready.Contains))
            {
                RememberReady();
                Finish(ClusterPhase.Ready, $"{string.Join(", ", nodes)} are Ready.");
                return;
            }

            await Task.Delay(pollInterval, time, cancellationToken);
        }

        var limit = string.Create(CultureInfo.InvariantCulture, $"{BootTimeout.TotalMinutes:0} minutes");
        Finish(ClusterPhase.Failed, ready is null
            ? $"Couldn't list the cluster's nodes within {limit}."
            : $"Not Ready after {limit}: {string.Join(", ", nodes.Where(node => !ready.Contains(node)))}.");
    }

    public async Task ReportAsync(HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (await Attempt.UnlessCancelledAsync(() => finished.Task.WaitAsync(connection.Closed), connection.Closed))
        {
            await connection.SendAsync(new HarnessFrame { ClusterStatus = await finished.Task });
        }
    }

    private void Finish(ClusterPhase phase, string message)
    {
        Log.Info($"cluster {phase}: {message}");
        finished.TrySetResult(new ClusterStatus { Phase = phase, Message = message });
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

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Processes;
using KubernetesLearning.Harness.Transport;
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

        var started = time.GetTimestamp();
        IReadOnlyCollection<string>? ready = null;
        try
        {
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
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var limit = string.Create(CultureInfo.InvariantCulture, $"{BootTimeout.TotalMinutes:0} minutes");
        Finish(ClusterPhase.Failed, ready is null
            ? $"Couldn't list the cluster's nodes within {limit}."
            : $"Not Ready after {limit}: {string.Join(", ", nodes.Where(node => !ready.Contains(node)))}.");
    }

    public async Task ReportAsync(HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ClusterStatus status;
        try
        {
            status = await finished.Task.WaitAsync(connection.Closed);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await connection.SendAsync(new HarnessFrame { ClusterStatus = status });
    }

    private void Finish(ClusterPhase phase, string message)
    {
        Log.Info($"cluster {phase}: {message}");
        finished.TrySetResult(new ClusterStatus { Phase = phase, Message = message });
    }

    private void RememberReady()
    {
        try
        {
            File.WriteAllText(readyFile, string.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"couldn't write {readyFile}: {exception.Message}");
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
        try
        {
            process.Start();
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(stopping.Token);
            var errors = process.StandardError.ReadToEndAsync(stopping.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(stopping.Token));
            if (process.ExitCode == 0)
            {
                return ParseReady(await output);
            }

            var error = (await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            LogProblem(error.LastOrDefault() ?? $"kubectl exited with {process.ExitCode}");
            return null;
        }
        catch (OperationCanceledException)
        {
            ChildProcess.Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
            LogProblem($"kubectl didn't finish within {pollTimeout.TotalSeconds:0} s");
            return null;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            LogProblem(exception.Message);
            return null;
        }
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

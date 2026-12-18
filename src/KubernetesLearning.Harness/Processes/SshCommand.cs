using KubernetesLearning.Harness.Diagnostics;

namespace KubernetesLearning.Harness.Processes;

public sealed class SshCommand : IDisposable
{
    private const int FailureExitCode = 255;

    private readonly string node;
    private readonly string logFile = Path.GetTempFileName();

    public SshCommand(string node, IEnumerable<string> argv)
    {
        ArgumentException.ThrowIfNullOrEmpty(node);
        ArgumentNullException.ThrowIfNull(argv);
        this.node = node;
        Argv = ["ssh", "-E", logFile, "-o", "LogLevel=DEBUG1", "-o", "BatchMode=yes", node, string.Join(' ', argv.Select(Quote))];
    }

    public IReadOnlyList<string> Argv { get; }

    public string? ConnectionFailure(int exitCode)
    {
        if (exitCode != FailureExitCode)
        {
            return null;
        }

        var lines = File.ReadAllLines(logFile);
        if (lines.Any(line => line.Contains(" rtype exit-", StringComparison.Ordinal)))
        {
            return null;
        }

        if (lines.Any(line => line.StartsWith("Authenticated to ", StringComparison.Ordinal)))
        {
            return $"The ssh connection to {node} was lost.";
        }

        var reason = lines.LastOrDefault(line => !line.StartsWith("debug1: ", StringComparison.Ordinal));
        Log.Warn($"ssh to {node} failed: {reason ?? "no reason given"}");
        return $"Couldn't reach {node} over ssh.";
    }

    public void Dispose()
    {
        try
        {
            File.Delete(logFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"couldn't delete {logFile}: {exception.Message}");
        }
    }

    private static string Quote(string argument) => $"'{argument.Replace("'", @"'\''", StringComparison.Ordinal)}'";
}

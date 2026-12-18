using System.ComponentModel;
using System.Diagnostics;
using KubernetesLearning.Harness.Diagnostics;

namespace KubernetesLearning.Harness.Processes;

public static class ChildProcess
{
    private static readonly TimeSpan killLimit = TimeSpan.FromSeconds(2);

    public static ProcessStartInfo? Prepare(IReadOnlyList<string> argv)
    {
        ArgumentNullException.ThrowIfNull(argv);
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in argv.Skip(1))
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

        info.Environment.TryGetValue("PATH", out var path);
        if (Resolve(argv[0], info.WorkingDirectory, path) is not { } program)
        {
            return null;
        }

        info.FileName = program;
        return info;
    }

    public static void Kill(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(killLimit);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or AggregateException)
        {
            if (exception is AggregateException)
            {
                Log.Warn($"couldn't kill every process of {process.Id}: {exception.Message}");
            }
        }
    }

    private static string? Resolve(string program, string workingDirectory, string? path)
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
}

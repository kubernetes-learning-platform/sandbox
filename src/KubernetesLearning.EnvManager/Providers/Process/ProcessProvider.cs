using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using KubernetesLearning.EnvManager.Relay;
using KubernetesLearning.Shared;
using SystemProcess = System.Diagnostics.Process;

namespace KubernetesLearning.EnvManager.Providers.Process;

public sealed partial class ProcessProvider : ISandboxProvider, IAsyncDisposable
{
    private static readonly string[] passedVariables = ["PATH", "HOME", "USER", "LOGNAME", "LANG", "TMPDIR", "DOTNET_ROOT"];
    private static readonly TimeSpan exitTimeout = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, SystemProcess> processes = new(StringComparer.Ordinal);
    private readonly string harnessPath;
    private readonly string harnessUrl;
    private readonly ILogger<ProcessProvider> logger;

    public ProcessProvider(EnvManagerSettings settings, ILogger<ProcessProvider> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        harnessPath = settings.ProcessHarnessPath
            ?? throw new ArgumentException("The process provider needs Process__HarnessPath.", nameof(settings));
        harnessUrl = HarnessUrl(settings.HarnessListen);
        this.logger = logger;
    }

    public IReadOnlyList<string> Nodes { get; } = [];

    public event EventHandler<SandboxExitedEventArgs>? Exited;

    public Task CreateAsync(SandboxSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo(harnessPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        startInfo.Environment.Clear();
        foreach (var name in passedVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                startInfo.Environment[name] = value;
            }
        }

        startInfo.Environment["Harness__Url"] = harnessUrl;
        startInfo.Environment["Harness__SandboxId"] = spec.Id;
        startInfo.Environment["Harness__Token"] = spec.Token;

        var process = new SystemProcess { StartInfo = startInfo, EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is { } text)
            {
                LogHarnessLine(logger, spec.Id, text);
            }
        };
        process.Exited += (_, _) => OnExited(spec.Id, process);
        if (!processes.TryAdd(spec.Id, process))
        {
            process.Dispose();
            throw new ProviderException($"Sandbox {spec.Id} already has a harness process.");
        }

        if (Attempt.Run<Win32Exception>(() => process.Start()) is { } failure)
        {
            processes.TryRemove(spec.Id, out _);
            process.Dispose();
            throw new ProviderException($"Couldn't start the harness at {harnessPath}: {failure.Message}", failure);
        }

        process.BeginErrorReadLine();
        LogStarted(logger, spec.Id, process.Id);
        return Task.CompletedTask;
    }

    public async Task DestroyAsync(string sandboxId, CancellationToken cancellationToken)
    {
        if (processes.TryRemove(sandboxId, out var process) && !await StopAsync(sandboxId, process))
        {
            processes.TryAdd(sandboxId, process);
            throw new ProviderException($"The harness of sandbox {sandboxId} still runs after being killed.");
        }
    }

    public Task<IReadOnlyCollection<string>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<string>>([.. processes.Keys]);

    public void Adopt(string sandboxId) =>
        throw new ProviderException($"Sandbox {sandboxId} can't be adopted: its harness stopped with envmgr.");

    public async ValueTask DisposeAsync()
    {
        foreach (var sandboxId in processes.Keys)
        {
            if (processes.TryRemove(sandboxId, out var process))
            {
                await StopAsync(sandboxId, process);
            }
        }
    }

    private async Task<bool> StopAsync(string sandboxId, SystemProcess process)
    {
        Attempt.Run<InvalidOperationException>(() => process.Kill(entireProcessTree: true));
        using var limit = new CancellationTokenSource(exitTimeout);
        var timedOut = await Attempt.RunAsync<OperationCanceledException>(() => process.WaitForExitAsync(limit.Token)) is not null;
        if (timedOut && !process.HasExited)
        {
            LogStillRunning(logger, sandboxId, exitTimeout.TotalSeconds);
            return false;
        }

        process.Dispose();
        LogStopped(logger, sandboxId);
        return true;
    }

    private void OnExited(string sandboxId, SystemProcess process)
    {
        if (!processes.TryRemove(new KeyValuePair<string, SystemProcess>(sandboxId, process)))
        {
            return;
        }

        process.WaitForExit();
        var code = process.ExitCode;
        process.Dispose();
        LogExited(logger, sandboxId, code);
        Exited?.Invoke(this, new SandboxExitedEventArgs(sandboxId, $"The harness exited with code {code}."));
    }

    private static string HarnessUrl(IPEndPoint listen)
    {
        var address = listen.Address.Equals(IPAddress.Any) ? IPAddress.Loopback
            : listen.Address.Equals(IPAddress.IPv6Any) ? IPAddress.IPv6Loopback
            : listen.Address;
        return $"ws://{new IPEndPoint(address, listen.Port)}{HarnessWebSocketEndpoint.Path}";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "harness {SandboxId}: {Line}")]
    private static partial void LogHarnessLine(ILogger logger, string sandboxId, string line);

    [LoggerMessage(Level = LogLevel.Information, Message = "Started the harness of sandbox {SandboxId} as process {ProcessId}")]
    private static partial void LogStarted(ILogger logger, string sandboxId, int processId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The harness of sandbox {SandboxId} didn't exit within {Seconds} s of being killed")]
    private static partial void LogStillRunning(ILogger logger, string sandboxId, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopped the harness of sandbox {SandboxId}")]
    private static partial void LogStopped(ILogger logger, string sandboxId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The harness of sandbox {SandboxId} exited with code {ExitCode}")]
    private static partial void LogExited(ILogger logger, string sandboxId, int exitCode);
}

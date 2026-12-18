using System.Collections.Concurrent;
using System.Security.Cryptography;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.EnvManager.Relay;
using KubernetesLearning.Shared;

namespace KubernetesLearning.EnvManager.Providers.Sysbox;

public sealed partial class SysboxProvider : ISandboxProvider, IAsyncDisposable
{
    private const string Label = "kubelab.sandbox";
    private const string WorkstationName = "workstation";

    private static readonly TimeSpan commandTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan removeTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan recheckDelay = TimeSpan.FromSeconds(2);
    private static readonly string[] nodeLimits = ["--memory=2g", "--memory-swap=2g", "--cpus=1.5", "--pids-limit=4096"];
    private static readonly string[] workstationLimits = ["--memory=1g", "--memory-swap=1g", "--cpus=1", "--pids-limit=1024"];

    private readonly ConcurrentDictionary<string, CancellationTokenSource> watches = new(StringComparer.Ordinal);
    private readonly IDocker docker;
    private readonly string nodeImage;
    private readonly string workstationImage;
    private readonly string harnessUrl;
    private readonly TimeProvider time;
    private readonly ILogger<SysboxProvider> logger;

    public SysboxProvider(IDocker docker, EnvManagerSettings settings, TimeProvider time, ILogger<SysboxProvider> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.docker = docker;
        this.time = time;
        this.logger = logger;
        nodeImage = settings.SysboxNodeImage
            ?? throw new ArgumentException("The Sysbox provider needs a node image.", nameof(settings));
        workstationImage = settings.SysboxWorkstationImage
            ?? throw new ArgumentException("The Sysbox provider needs a workstation image.", nameof(settings));
        harnessUrl = $"ws://{settings.HarnessListen}{HarnessWebSocketEndpoint.Path}";
    }

    public IReadOnlyList<string> Nodes { get; } = ["cp", "w1", "w2"];

    public event EventHandler<SandboxExitedEventArgs>? Exited;

    public async Task CreateAsync(SandboxSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();
        var learner = SshKeyPair.Create("learner");
        var harness = SshKeyPair.Create("harness");
        var clusterToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var nodeFiles = SandboxFiles.ForNode(clusterToken, learner, harness);
        var workstationFiles = SandboxFiles.ForWorkstation(harnessUrl, spec, learner, harness);

        await RunAsync(["network", "create", "--label", $"{Label}={spec.Id}", Network(spec.Id)]);
        await Task.WhenAll(
        [
            .. Nodes.Select(node => StartAsync(spec.Id, node, nodeImage, nodeLimits, nodeFiles, cancellationToken)),
            StartAsync(spec.Id, WorkstationName, workstationImage, workstationLimits, workstationFiles, cancellationToken),
        ]);
        Watch(spec.Id);
        LogStarted(logger, spec.Id);
    }

    public async Task DestroyAsync(string sandboxId, CancellationToken cancellationToken)
    {
        if (watches.TryRemove(sandboxId, out var watch))
        {
            await watch.CancelAsync();
        }

        var filter = $"label={Label}={sandboxId}";
        var containers = Lines(await RunAsync(["ps", "--all", "--quiet", "--filter", filter]));
        if (containers.Length > 0)
        {
            await docker.RunAsync(["rm", "--force", "--volumes", .. containers], removeTimeout, default, CancellationToken.None);
        }

        var networks = Lines(await RunAsync(["network", "ls", "--quiet", "--filter", filter]));
        if (networks.Length > 0)
        {
            await RunAsync(["network", "rm", .. networks]);
        }
    }

    public async Task<IReadOnlyCollection<string>> ListAsync(CancellationToken cancellationToken)
    {
        string[] format = ["--filter", $"label={Label}", "--format", $"{{{{.Label \"{Label}\"}}}}"];
        var containers = Lines(await docker.RunAsync(["ps", "--all", .. format], commandTimeout, default, cancellationToken));
        var networks = Lines(await docker.RunAsync(["network", "ls", .. format], commandTimeout, default, cancellationToken));
        return containers.Concat(networks).Where(SandboxIds.IsValid).ToHashSet(StringComparer.Ordinal);
    }

    public void Adopt(string sandboxId) => Watch(sandboxId);

    public async ValueTask DisposeAsync()
    {
        foreach (var watch in watches.Values)
        {
            await watch.CancelAsync();
        }
    }

    private static string Network(string sandboxId) => $"kl-sbx-{sandboxId}";

    private static string Container(string sandboxId, string machine) => $"kl-sbx-{sandboxId}-{machine}";

    private static string[] Lines(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private Task<string> RunAsync(IReadOnlyList<string> arguments, ReadOnlyMemory<byte> input = default) =>
        docker.RunAsync(arguments, commandTimeout, input, CancellationToken.None);

    private async Task StartAsync(
        string sandboxId,
        string machine,
        string image,
        string[] limits,
        ReadOnlyMemory<byte> files,
        CancellationToken cancellationToken)
    {
        var container = Container(sandboxId, machine);
        cancellationToken.ThrowIfCancellationRequested();
        await RunAsync(
        [
            "create", "--runtime=sysbox-runc", "--pull=never", "--log-driver=none", "--dns=127.0.0.1",
            "--name", container, "--hostname", machine, "--label", $"{Label}={sandboxId}",
            "--network", Network(sandboxId), "--network-alias", machine, .. limits, image,
        ]);
        await RunAsync(["cp", "-", $"{container}:/"], files);
        cancellationToken.ThrowIfCancellationRequested();
        await RunAsync(["start", container]);
    }

    private void Watch(string sandboxId)
    {
        var stopping = new CancellationTokenSource();
        if (watches.TryAdd(sandboxId, stopping))
        {
            _ = WatchAsync(sandboxId, stopping);
        }
    }

    private async Task WatchAsync(string sandboxId, CancellationTokenSource stopping)
    {
        var token = stopping.Token;
        if (await Attempt.UnlessCancelledAsync(() => WaitUntilStoppedAsync(sandboxId, token), token) && !token.IsCancellationRequested)
        {
            Exited?.Invoke(this, new SandboxExitedEventArgs(sandboxId, "The workstation container stopped."));
        }

        watches.TryRemove(new KeyValuePair<string, CancellationTokenSource>(sandboxId, stopping));
        stopping.Dispose();
    }

    private async Task WaitUntilStoppedAsync(string sandboxId, CancellationToken cancellationToken)
    {
        var workstation = Container(sandboxId, WorkstationName);
        do
        {
            var failure = await Attempt.RunAsync<ProviderException>(
                () => docker.RunAsync(["wait", workstation], Timeout.InfiniteTimeSpan, default, cancellationToken));
            if (failure is not null)
            {
                LogWatchFailed(logger, sandboxId, failure.Message);
            }

            await Task.Delay(recheckDelay, time, cancellationToken);
        }
        while (await IsRunningAsync(workstation));
    }

    private async Task<bool> IsRunningAsync(string container)
    {
        var running = string.Empty;
        await Attempt.RunAsync<ProviderException>(
            async () => running = await RunAsync(["inspect", "--format", "{{.State.Running}}", container]));
        return running.Trim() == "true";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Started the containers of sandbox {SandboxId}")]
    private static partial void LogStarted(ILogger logger, string sandboxId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Watching the workstation of sandbox {SandboxId} failed: {Reason}")]
    private static partial void LogWatchFailed(ILogger logger, string sandboxId, string reason);
}

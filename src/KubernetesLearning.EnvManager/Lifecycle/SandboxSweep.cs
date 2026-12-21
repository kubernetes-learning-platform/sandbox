using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Lifecycle;

public sealed partial class SandboxSweep(
    EnvManagerSettings settings,
    SandboxRegistry registry,
    TimeProvider time,
    ILogger<SandboxSweep> logger) : BackgroundService
{
    private static readonly TimeSpan interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await Attempt.UnlessCancelledAsync(() => Task.Delay(interval, time, stoppingToken), stoppingToken))
        {
            await Task.WhenAll(registry.List().Where(NeedsDestroying).Select(entry => DestroyAsync(entry, stoppingToken)));
        }
    }

    private bool NeedsDestroying(SandboxEntry entry)
    {
        if (entry.Status.Phase == SandboxPhase.Destroying)
        {
            return entry.Destroying is null or { IsFaulted: true };
        }

        if (time.GetUtcNow() - entry.CreatedAt < settings.MaxLifetime)
        {
            return false;
        }

        LogOutlived(logger, entry.Id, settings.MaxLifetime);
        return true;
    }

    private Task<Exception?> DestroyAsync(SandboxEntry entry, CancellationToken stoppingToken) =>
        Attempt.RunAsync<Exception>(() => registry.DestroyAsync(entry.Id, stoppingToken));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sandbox {SandboxId} outlived Sandbox__MaxLifetime ({MaxLifetime})")]
    private static partial void LogOutlived(ILogger logger, string sandboxId, TimeSpan maxLifetime);
}

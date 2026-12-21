using KubernetesLearning.EnvManager.Providers;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Lifecycle;

public sealed partial class SandboxRegistry
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, SandboxEntry> sandboxes = new(StringComparer.Ordinal);
    private readonly ISandboxProvider provider;
    private readonly StateStore store;
    private readonly int maxConcurrent;
    private readonly TimeProvider time;
    private readonly ILogger<SandboxRegistry> logger;
    private TaskCompletionSource roomFreed = NewSignal();

    public SandboxRegistry(
        ISandboxProvider provider,
        StateStore store,
        EnvManagerSettings settings,
        TimeProvider time,
        ILogger<SandboxRegistry> logger)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(settings);
        this.provider = provider;
        this.store = store;
        this.time = time;
        this.logger = logger;
        maxConcurrent = settings.MaxConcurrent;
        Host = $"http://{settings.GrpcListen}";
        provider.Exited += OnProviderExited;
    }

    public string Host { get; }

    public bool HasRoom
    {
        get
        {
            lock (gate)
            {
                return sandboxes.Count < maxConcurrent;
            }
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        store.EnsureCreated();
        var running = await provider.ListAsync(cancellationToken);
        var removed = store.RemoveAllExcept(running);
        if (removed > 0)
        {
            LogStaleStateRemoved(logger, removed);
        }

        foreach (var sandboxId in running)
        {
            AdoptOrDestroy(sandboxId);
        }
    }

    public SandboxEntry? Find(string sandboxId)
    {
        lock (gate)
        {
            return sandboxes.GetValueOrDefault(sandboxId);
        }
    }

    public IReadOnlyList<SandboxEntry> List()
    {
        lock (gate)
        {
            return [.. sandboxes.Values.OrderBy(entry => entry.CreatedAt)];
        }
    }

    public async Task WaitForRoomAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task next;
            lock (gate)
            {
                if (sandboxes.Count < maxConcurrent)
                {
                    return;
                }

                next = roomFreed.Task;
            }

            await next.WaitAsync(cancellationToken);
        }
    }

    public async Task<SandboxEntry> CreateAsync(string? requestId, CancellationToken cancellationToken)
    {
        if (requestId is not null && FindByRequest(requestId) is { } existing)
        {
            await existing.Created.WaitAsync(cancellationToken);
            return existing;
        }

        var token = SandboxTokens.New();
        var state = new SandboxState(SandboxIds.New(), SandboxTokens.Hash(token), time.GetUtcNow(), RequestId: requestId);
        var entry = new SandboxEntry(state, provider.Nodes);
        lock (gate)
        {
            if (sandboxes.Count >= maxConcurrent)
            {
                throw new SandboxLimitException(
                    $"envmgr already runs Sandbox__MaxConcurrent ({maxConcurrent}) sandboxes. Destroy one first.");
            }

            sandboxes.Add(entry.Id, entry);
        }

        try
        {
            store.Save(state);
            await provider.CreateAsync(new SandboxSpec(entry.Id, token), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            store.Save(state with { Finished = true });
            LogCreated(logger, entry.Id);
            return entry;
        }
        catch (Exception exception)
        {
            LogCreateFailed(logger, exception, entry.Id);
            await RemoveFailedCreateAsync(entry);
            throw;
        }
        finally
        {
            entry.MarkCreated();
        }
    }

    public async Task<bool> DestroyAsync(string sandboxId, CancellationToken cancellationToken)
    {
        if (Find(sandboxId) is not { } entry)
        {
            return false;
        }

        await entry.Created.WaitAsync(cancellationToken);
        Task destroying;
        lock (gate)
        {
            if (!sandboxes.ContainsKey(sandboxId))
            {
                return false;
            }

            if (entry.Destroying is null or { IsFaulted: true })
            {
                entry.Destroying = Task.Run(() => DestroyCoreAsync(entry), CancellationToken.None);
            }

            destroying = entry.Destroying;
        }

        await destroying.WaitAsync(cancellationToken);
        return true;
    }

    public void SetStatus(SandboxEntry entry, SandboxPhase phase, string message)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.TrySetStatus(phase, message, time.GetUtcNow()))
        {
            LogStatus(logger, entry.Id, phase, message);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private SandboxEntry? FindByRequest(string requestId)
    {
        lock (gate)
        {
            return sandboxes.Values.FirstOrDefault(entry =>
                entry.RequestId == requestId && entry.Destroying is null && entry.Status.Phase != SandboxPhase.Destroying);
        }
    }

    private void AdoptOrDestroy(string sandboxId)
    {
        var state = store.Load(sandboxId);
        var entry = new SandboxEntry(
            state ?? new SandboxState(sandboxId, SandboxTokens.Hash(SandboxTokens.New()), time.GetUtcNow()),
            provider.Nodes,
            adopted: true);
        entry.MarkCreated();
        lock (gate)
        {
            sandboxes.Add(entry.Id, entry);
        }

        if (state is { Finished: true })
        {
            provider.Adopt(sandboxId);
            SetStatus(entry, SandboxPhase.Booting, "envmgr restarted. Waiting for the sandbox's harness.");
            return;
        }

        LogLeftoverFound(logger, sandboxId);
        entry.BeginDestroy("Destroying a sandbox that was never finished or isn't known.", time.GetUtcNow());
        lock (gate)
        {
            entry.Destroying = Task.Run(() => DestroyCoreAsync(entry), CancellationToken.None);
        }
    }

    private async Task DestroyCoreAsync(SandboxEntry entry)
    {
        entry.BeginDestroy("Destroying the sandbox.", time.GetUtcNow());
        LogDestroying(logger, entry.Id);
        try
        {
            await provider.DestroyAsync(entry.Id, CancellationToken.None);
            store.Delete(entry.Id);
        }
        catch (Exception exception)
        {
            LogDestroyFailed(logger, exception, entry.Id);
            entry.BeginDestroy($"Destroying the sandbox failed: {exception.Message}", time.GetUtcNow());
            throw;
        }

        Forget(entry);
        LogDestroyed(logger, entry.Id);
    }

    private async Task RemoveFailedCreateAsync(SandboxEntry entry)
    {
        entry.BeginDestroy("Creating the sandbox failed.", time.GetUtcNow());
        var failure = await Attempt.RunAsync<Exception>(async () =>
        {
            await provider.DestroyAsync(entry.Id, CancellationToken.None);
            store.Delete(entry.Id);
            Forget(entry);
        });
        if (failure is not null)
        {
            LogCleanupFailed(logger, failure, entry.Id);
            entry.BeginDestroy($"Cleaning up after the failed create failed: {failure.Message}", time.GetUtcNow());
        }
    }

    private void Forget(SandboxEntry entry)
    {
        lock (gate)
        {
            sandboxes.Remove(entry.Id);
            roomFreed.TrySetResult();
            roomFreed = NewSignal();
        }

        entry.Remove();
        entry.Dispose();
    }

    private void OnProviderExited(object? sender, SandboxExitedEventArgs exited)
    {
        if (Find(exited.SandboxId) is { } entry)
        {
            SetStatus(entry, SandboxPhase.Failed, exited.Reason);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} state files of sandboxes that no longer exist")]
    private static partial void LogStaleStateRemoved(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Found sandbox {SandboxId}, which was never finished or isn't known")]
    private static partial void LogLeftoverFound(ILogger logger, string sandboxId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Created sandbox {SandboxId}")]
    private static partial void LogCreated(ILogger logger, string sandboxId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Creating sandbox {SandboxId} failed; removing what it left")]
    private static partial void LogCreateFailed(ILogger logger, Exception exception, string sandboxId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sandbox {SandboxId} is {Phase}: {Message}")]
    private static partial void LogStatus(ILogger logger, string sandboxId, SandboxPhase phase, string message);

    [LoggerMessage(Level = LogLevel.Information, Message = "Destroying sandbox {SandboxId}")]
    private static partial void LogDestroying(ILogger logger, string sandboxId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Destroying sandbox {SandboxId} failed")]
    private static partial void LogDestroyFailed(ILogger logger, Exception exception, string sandboxId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Destroyed sandbox {SandboxId}")]
    private static partial void LogDestroyed(ILogger logger, string sandboxId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Cleaning up sandbox {SandboxId} after its failed create failed")]
    private static partial void LogCleanupFailed(ILogger logger, Exception exception, string sandboxId);
}

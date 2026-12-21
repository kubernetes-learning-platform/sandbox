using Google.Protobuf.WellKnownTypes;
using KubernetesLearning.EnvManager.Relay;
using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Lifecycle;

public sealed class SandboxEntry : IDisposable
{
    private readonly Lock gate = new();
    private readonly List<StatusWatch> watches = [];
    private readonly CancellationTokenSource gone = new();
    private readonly TaskCompletionSource created = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SandboxStatus status;
    private bool removed;

    public SandboxEntry(SandboxState state, IReadOnlyList<string> nodes, bool adopted = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(nodes);
        Id = state.Id;
        TokenSha256 = state.TokenSha256;
        CreatedAt = state.CreatedAt;
        RequestId = state.RequestId;
        Nodes = nodes;
        Link = new RelayLink(apiSeen: adopted);
        Gone = gone.Token;
        status = NewStatus(SandboxPhase.Booting, string.Empty, state.CreatedAt);
    }

    public string Id { get; }

    public string TokenSha256 { get; }

    public DateTimeOffset CreatedAt { get; }

    public string? RequestId { get; }

    public IReadOnlyList<string> Nodes { get; }

    public RelayLink Link { get; }

    public CancellationToken Gone { get; }

    public Task Created => created.Task;

    public Task? Destroying { get; set; }

    public SandboxStatus Status
    {
        get
        {
            lock (gate)
            {
                return status;
            }
        }
    }

    public void MarkCreated() => created.TrySetResult();

    public bool TrySetStatus(SandboxPhase phase, string message, DateTimeOffset at)
    {
        lock (gate)
        {
            if (removed || status.Phase == SandboxPhase.Destroying || (status.Phase == phase && status.Message == message))
            {
                return false;
            }

            Publish(NewStatus(phase, message, at));
            return true;
        }
    }

    public void BeginDestroy(string message, DateTimeOffset at)
    {
        lock (gate)
        {
            if (!removed && (status.Phase != SandboxPhase.Destroying || status.Message != message))
            {
                Publish(NewStatus(SandboxPhase.Destroying, message, at));
            }
        }

        gone.Cancel();
    }

    public void Remove()
    {
        lock (gate)
        {
            removed = true;
            foreach (var watch in watches)
            {
                watch.Complete();
            }

            watches.Clear();
        }

        gone.Cancel();
    }

    public StatusWatch Watch()
    {
        var watch = new StatusWatch(this);
        lock (gate)
        {
            watch.Push(status);
            if (removed)
            {
                watch.Complete();
            }
            else
            {
                watches.Add(watch);
            }
        }

        return watch;
    }

    public void Unwatch(StatusWatch watch)
    {
        lock (gate)
        {
            watches.Remove(watch);
        }
    }

    public void Dispose() => gone.Dispose();

    public Sandbox Describe(string host)
    {
        var sandbox = new Sandbox
        {
            Id = Id,
            Phase = Status.Phase,
            Host = host,
            CreatedAt = Timestamp.FromDateTimeOffset(CreatedAt),
        };
        sandbox.Nodes.AddRange(Nodes);
        return sandbox;
    }

    private void Publish(SandboxStatus next)
    {
        status = next;
        foreach (var watch in watches)
        {
            watch.Push(next);
        }
    }

    private SandboxStatus NewStatus(SandboxPhase phase, string message, DateTimeOffset at) => new()
    {
        SandboxId = Id,
        Phase = phase,
        Message = message,
        At = Timestamp.FromDateTimeOffset(at),
    };
}

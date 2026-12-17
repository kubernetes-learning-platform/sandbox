using System.Threading.Channels;
using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Lifecycle;

public sealed class StatusWatch(SandboxEntry entry) : IDisposable
{
    private const int Capacity = 64;

    private readonly Channel<SandboxStatus> statuses = Channel.CreateBounded<SandboxStatus>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelReader<SandboxStatus> Statuses => statuses.Reader;

    public void Push(SandboxStatus status) => statuses.Writer.TryWrite(status);

    public void Complete() => statuses.Writer.TryComplete();

    public void Dispose()
    {
        entry.Unwatch(this);
        Complete();
    }
}

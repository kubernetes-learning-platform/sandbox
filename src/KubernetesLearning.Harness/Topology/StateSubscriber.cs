using System.Threading.Channels;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Topology;

public sealed class StateSubscriber
{
    private const int EventCapacity = 512;

    private readonly Channel<ClusterEvent> events = Channel.CreateBounded<ClusterEvent>(
        new BoundedChannelOptions(EventCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private int restart;

    public WakeSignal Wake { get; } = new();

    public ChannelReader<ClusterEvent> Events => events.Reader;

    public void Add(ClusterEvent clusterEvent) => events.Writer.TryWrite(clusterEvent);

    public void Restart()
    {
        Volatile.Write(ref restart, 1);
        Wake.Raise();
    }

    public bool TakeRestart() => Interlocked.Exchange(ref restart, 0) != 0;
}

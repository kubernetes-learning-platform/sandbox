using System.Threading.Channels;

namespace KubernetesLearning.Harness.Topology;

public sealed class WakeSignal
{
    private readonly Channel<bool> pending = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public void Raise() => pending.Writer.TryWrite(true);

    public async Task WaitAsync(CancellationToken cancellationToken) => await pending.Reader.ReadAsync(cancellationToken);
}

using System.Threading.Channels;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Transport;

public sealed class HarnessConnection(ChannelWriter<HarnessFrame> outgoing, CancellationToken closed)
{
    public CancellationToken Closed { get; } = closed;

    public async ValueTask<bool> SendAsync(HarnessFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(Closed, cancellationToken);
        return await Attempt.RunAsync<OperationCanceledException, ChannelClosedException>(
            () => outgoing.WriteAsync(frame, either.Token).AsTask()) is null;
    }
}

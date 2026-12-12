using System.Threading.Channels;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Transport;

public sealed class HarnessConnection(ChannelWriter<HarnessFrame> outgoing, CancellationToken closed)
{
    public CancellationToken Closed { get; } = closed;

    public async ValueTask<bool> SendAsync(HarnessFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        try
        {
            if (cancellationToken.CanBeCanceled)
            {
                using var either = CancellationTokenSource.CreateLinkedTokenSource(Closed, cancellationToken);
                await outgoing.WriteAsync(frame, either.Token);
            }
            else
            {
                await outgoing.WriteAsync(frame, Closed);
            }

            return true;
        }
        catch (Exception exception) when (exception is OperationCanceledException or ChannelClosedException)
        {
            return false;
        }
    }
}

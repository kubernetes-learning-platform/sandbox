using KubernetesLearning.Harness.Cluster;
using KubernetesLearning.Harness.Topology;
using KubernetesLearning.Harness.Transport;

namespace KubernetesLearning.Harness.Hosting;

public sealed class HarnessHost(IHarnessTransport transport, FrameRouter router, ClusterBootstrap bootstrap, StatePublisher state)
{
    public static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(5);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var watching = Task.WhenAll(bootstrap.RunAsync(cancellationToken), state.RunAsync(cancellationToken));
        await transport.RunAsync(state.ServeAsync, router.RouteAsync, cancellationToken);
        await watching;
        await router.WaitForHandlersAsync(ShutdownLimit);
    }
}

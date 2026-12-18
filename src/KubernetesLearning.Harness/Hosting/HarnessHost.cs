using KubernetesLearning.Harness.Cluster;
using KubernetesLearning.Harness.Transport;

namespace KubernetesLearning.Harness.Hosting;

public sealed class HarnessHost(IHarnessTransport transport, FrameRouter router, ClusterBootstrap bootstrap)
{
    public static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(5);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var booting = bootstrap.RunAsync(cancellationToken);
        await transport.RunAsync(bootstrap.ReportAsync, router.RouteAsync, cancellationToken);
        await booting;
        await router.WaitForHandlersAsync(ShutdownLimit);
    }
}

using KubernetesLearning.Harness.Transport;

namespace KubernetesLearning.Harness.Hosting;

public sealed class HarnessHost(IHarnessTransport transport, FrameRouter router)
{
    public static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(5);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await transport.RunAsync(router.RouteAsync, cancellationToken);
        await router.WaitForHandlersAsync(ShutdownLimit);
    }
}

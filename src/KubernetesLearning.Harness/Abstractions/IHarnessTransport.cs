using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Transport;

public interface IHarnessTransport
{
    Task RunAsync(
        Func<HarnessConnection, Task> onConnected,
        Func<HarnessFrame, HarnessConnection, Task> onFrame,
        CancellationToken cancellationToken);
}

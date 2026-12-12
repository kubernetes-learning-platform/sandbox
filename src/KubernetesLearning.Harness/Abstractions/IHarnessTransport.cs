using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Transport;

public interface IHarnessTransport
{
    Task RunAsync(Func<HarnessFrame, HarnessConnection, Task> onFrame, CancellationToken cancellationToken);
}

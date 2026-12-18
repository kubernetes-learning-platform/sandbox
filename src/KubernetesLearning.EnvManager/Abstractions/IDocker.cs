namespace KubernetesLearning.EnvManager.Providers.Sysbox;

public interface IDocker
{
    Task<string> RunAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        ReadOnlyMemory<byte> input = default,
        CancellationToken cancellationToken = default);
}

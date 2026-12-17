namespace KubernetesLearning.EnvManager.Lifecycle;

public sealed class SandboxLimitException : Exception
{
    public SandboxLimitException()
    {
    }

    public SandboxLimitException(string message)
        : base(message)
    {
    }

    public SandboxLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

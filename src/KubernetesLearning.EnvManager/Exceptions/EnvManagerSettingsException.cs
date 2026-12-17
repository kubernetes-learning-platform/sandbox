namespace KubernetesLearning.EnvManager;

public sealed class EnvManagerSettingsException : Exception
{
    public EnvManagerSettingsException()
    {
    }

    public EnvManagerSettingsException(string message)
        : base(message)
    {
    }

    public EnvManagerSettingsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

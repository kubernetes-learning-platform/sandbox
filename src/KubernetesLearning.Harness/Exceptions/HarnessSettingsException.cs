namespace KubernetesLearning.Harness;

public sealed class HarnessSettingsException : Exception
{
    public HarnessSettingsException()
    {
    }

    public HarnessSettingsException(string message)
        : base(message)
    {
    }

    public HarnessSettingsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

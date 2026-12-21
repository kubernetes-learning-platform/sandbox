namespace KubernetesLearning.EnvManager.Queue;

public sealed class QueueConsumerException : Exception
{
    public QueueConsumerException()
    {
    }

    public QueueConsumerException(string message)
        : base(message)
    {
    }

    public QueueConsumerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

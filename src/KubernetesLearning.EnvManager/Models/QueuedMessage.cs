namespace KubernetesLearning.EnvManager.Queue;

public sealed record QueuedMessage(ulong DeliveryTag, string? MessageId, ReadOnlyMemory<byte> Body);

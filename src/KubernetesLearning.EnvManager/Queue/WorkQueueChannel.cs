using Google.Protobuf;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace KubernetesLearning.EnvManager.Queue;

public sealed class WorkQueueChannel : IAsyncDisposable
{
    public const string ProvisionQueue = "sandbox.provision";
    public const string TeardownQueue = "sandbox.teardown";
    public const string ResultsQueue = "sandbox.results";
    public const string ProvisionDeadQueue = "sandbox.provision.dead";
    public const string TeardownDeadQueue = "sandbox.teardown.dead";

    private const string ContentType = "application/x-protobuf";
    private const int DeliveryLimit = 3;
    private static readonly TimeSpan confirmTimeout = TimeSpan.FromSeconds(10);

    private readonly IChannel channel;
    private readonly CancellationTokenSource closed = new();

    private WorkQueueChannel(IChannel channel)
    {
        this.channel = channel;
        Closed = closed.Token;
        channel.ChannelShutdownAsync += (_, _) => closed.CancelAsync();
    }

    public CancellationToken Closed { get; }

    public static async Task<WorkQueueChannel> OpenAsync(IConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var opened = new WorkQueueChannel(await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken));
        try
        {
            await opened.DeclareAsync(cancellationToken);
            await opened.channel.BasicQosAsync(0, prefetchCount: 1, global: false, cancellationToken);
            return opened;
        }
        catch
        {
            await opened.DisposeAsync();
            throw;
        }
    }

    public async Task<QueuedMessage> TakeAsync(string queue, CancellationToken cancellationToken)
    {
        var taken = new TaskCompletionSource<QueuedMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) =>
        {
            taken.TrySetResult(new QueuedMessage(delivery.DeliveryTag, delivery.BasicProperties.MessageId, delivery.Body.ToArray()));
            return Task.CompletedTask;
        };
        consumer.UnregisteredAsync += (_, _) =>
        {
            taken.TrySetException(new QueueConsumerException($"RabbitMQ cancelled the consumer on {queue}."));
            return Task.CompletedTask;
        };
        var tag = await channel.BasicConsumeAsync(queue, autoAck: false, consumer, cancellationToken);
        var message = await taken.Task.WaitAsync(cancellationToken);
        await channel.BasicCancelAsync(tag, noWait: false, cancellationToken);
        return message;
    }

    public async Task PublishAsync(string queue, IMessage message, string requestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var properties = new BasicProperties
        {
            MessageId = requestId,
            Type = message.Descriptor.FullName,
            ContentType = ContentType,
            Persistent = true,
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(confirmTimeout);
        await channel.BasicPublishAsync(string.Empty, queue, mandatory: true, properties, message.ToByteArray(), limit.Token);
    }

    public ValueTask AckAsync(QueuedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return channel.BasicAckAsync(message.DeliveryTag, multiple: false, cancellationToken);
    }

    public ValueTask RejectAsync(QueuedMessage message, bool requeue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return channel.BasicRejectAsync(message.DeliveryTag, requeue, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await channel.DisposeAsync();
        closed.Dispose();
    }

    private static Dictionary<string, object?> Arguments(string? deadLetterQueue = null)
    {
        var arguments = new Dictionary<string, object?> { ["x-queue-type"] = "quorum" };
        if (deadLetterQueue is not null)
        {
            arguments["x-delivery-limit"] = DeliveryLimit;
            arguments["x-dead-letter-exchange"] = string.Empty;
            arguments["x-dead-letter-routing-key"] = deadLetterQueue;
        }

        return arguments;
    }

    private async Task DeclareAsync(CancellationToken cancellationToken)
    {
        (string Queue, string? DeadLetterQueue)[] queues =
        [
            (ProvisionQueue, ProvisionDeadQueue),
            (TeardownQueue, TeardownDeadQueue),
            (ResultsQueue, null),
            (ProvisionDeadQueue, null),
            (TeardownDeadQueue, null),
        ];
        foreach (var (queue, deadLetterQueue) in queues)
        {
            await channel.QueueDeclareAsync(
                queue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                Arguments(deadLetterQueue),
                cancellationToken: cancellationToken);
        }
    }
}

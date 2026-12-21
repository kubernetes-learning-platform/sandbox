using Google.Protobuf;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace KubernetesLearning.EnvManager.Queue;

public sealed partial class WorkQueueWorker(
    EnvManagerSettings settings,
    SandboxRegistry registry,
    TimeProvider time,
    IHostApplicationLifetime lifetime,
    ILogger<WorkQueueWorker> logger) : BackgroundService
{
    private const string ClientName = "kubelab-envmgr";
    private const string CreateFailure = "Your cluster couldn't be created. Start a new session.";
    private static readonly TimeSpan retryPause = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.RabbitMqUrl is not { } url)
        {
            LogDisabled(logger);
            return;
        }

        if (!await StartedAsync(stoppingToken))
        {
            return;
        }

        while (true)
        {
            var failure = await Attempt.RunAsync<RabbitMQClientException, IOException, OperationCanceledException, QueueConsumerException>(
                () => ServeAsync(url, stoppingToken));
            if (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            LogDisconnected(logger, retryPause.TotalSeconds, ReasonOf(failure));
            if (!await Attempt.UnlessCancelledAsync(() => Task.Delay(retryPause, time, stoppingToken), stoppingToken))
            {
                return;
            }
        }
    }

    private static string ReasonOf(Exception? failure) =>
        failure is null or OperationCanceledException ? "the connection closed" : failure.GetBaseException().Message;

    private static T? Parse<T>(MessageParser<T> parser, QueuedMessage message)
        where T : class, IMessage<T>
    {
        T? parsed = null;
        Attempt.Run<InvalidProtocolBufferException>(() => parsed = parser.ParseFrom(message.Body.Span));
        return parsed;
    }

    private async Task<bool> StartedAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        return await Attempt.UnlessCancelledAsync(() => started.Task.WaitAsync(stoppingToken), stoppingToken);
    }

    private async Task ServeAsync(Uri url, CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory { Uri = url, AutomaticRecoveryEnabled = false, TopologyRecoveryEnabled = false };
        await using var connection = await factory.CreateConnectionAsync(ClientName, stoppingToken);
        await using var starts = await WorkQueueChannel.OpenAsync(connection, stoppingToken);
        await using var teardowns = await WorkQueueChannel.OpenAsync(connection, stoppingToken);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, starts.Closed, teardowns.Closed);
        LogConnected(logger);
        Task[] consumers =
        [
            TakeStartsAsync(starts, ended.Token, stoppingToken),
            TakeTeardownsAsync(teardowns, ended.Token, stoppingToken),
        ];
        await Task.WhenAny(consumers);
        await ended.CancelAsync();
        await Task.WhenAll(consumers);
    }

    private async Task TakeStartsAsync(WorkQueueChannel queue, CancellationToken ended, CancellationToken stoppingToken)
    {
        while (true)
        {
            if (!registry.HasRoom)
            {
                LogFull(logger);
                await registry.WaitForRoomAsync(ended);
            }

            var message = await queue.TakeAsync(WorkQueueChannel.ProvisionQueue, ended);
            if (Parse(ProvisionRequest.Parser, message) is not { } request || !Guid.TryParse(request.RequestId, out var requestId))
            {
                LogUnreadable(logger, WorkQueueChannel.ProvisionQueue);
                await queue.RejectAsync(message, requeue: false, ended);
                continue;
            }

            var result = await CreateAsync(requestId, ended, stoppingToken);
            await queue.PublishAsync(WorkQueueChannel.ResultsQueue, result, result.RequestId, ended);
            await queue.AckAsync(message, ended);
        }
    }

    private async Task<ProvisionResult> CreateAsync(Guid requestId, CancellationToken ended, CancellationToken stoppingToken)
    {
        var result = new ProvisionResult { RequestId = requestId.ToString() };
        while (true)
        {
            SandboxEntry? sandbox = null;
            var failure = await Attempt.RunAsync<Exception>(
                async () => sandbox = await registry.CreateAsync(result.RequestId, stoppingToken));
            stoppingToken.ThrowIfCancellationRequested();
            if (sandbox is not null)
            {
                LogStarted(logger, requestId, sandbox.Id);
                result.Provisioned = new Provisioned { SandboxId = sandbox.Id, Host = registry.Host };
                return result;
            }

            if (failure is not SandboxLimitException)
            {
                LogStartFailed(logger, requestId);
                result.Failed = new Error { Code = ErrorCode.Internal, Message = CreateFailure, Retryable = true };
                return result;
            }

            await registry.WaitForRoomAsync(ended);
        }
    }

    private async Task TakeTeardownsAsync(WorkQueueChannel queue, CancellationToken ended, CancellationToken stoppingToken)
    {
        while (true)
        {
            var message = await queue.TakeAsync(WorkQueueChannel.TeardownQueue, ended);
            if (Parse(TeardownRequest.Parser, message) is not { } request || !SandboxIds.IsValid(request.SandboxId))
            {
                LogUnreadable(logger, WorkQueueChannel.TeardownQueue);
                await queue.RejectAsync(message, requeue: false, ended);
                continue;
            }

            var existed = false;
            var failure = await Attempt.RunAsync<Exception>(
                async () => existed = await registry.DestroyAsync(request.SandboxId, stoppingToken));
            stoppingToken.ThrowIfCancellationRequested();
            if (failure is null)
            {
                LogTornDown(logger, request.SandboxId, existed);
                await queue.AckAsync(message, ended);
                continue;
            }

            await Task.Delay(retryPause, time, ended);
            await queue.RejectAsync(message, requeue: true, ended);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "RabbitMq__Url isn't set, so sandboxes come only from CreateSandbox")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to the work queue")]
    private static partial void LogConnected(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No connection to the work queue; trying again in {Seconds} s: {Reason}")]
    private static partial void LogDisconnected(ILogger logger, double seconds, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "No room for another sandbox; starts wait in the queue")]
    private static partial void LogFull(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId} has sandbox {SandboxId}")]
    private static partial void LogStarted(ILogger logger, Guid requestId, string sandboxId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request {RequestId} got no sandbox")]
    private static partial void LogStartFailed(ILogger logger, Guid requestId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Teardown of sandbox {SandboxId} is done; it existed: {Existed}")]
    private static partial void LogTornDown(ILogger logger, string sandboxId, bool existed);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dropped an unreadable message from {Queue} to its dead-letter queue")]
    private static partial void LogUnreadable(ILogger logger, string queue);
}

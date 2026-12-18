using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Relay;

public sealed partial class HarnessWebSocketEndpoint(
    HarnessRelay relay,
    IHostApplicationLifetime lifetime,
    ILogger<HarnessWebSocketEndpoint> logger)
{
    public const string Path = "/harness";
    public const int MaxMessageBytes = 4 * 1024 * 1024;
    public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);

    private const int ReceiveChunkBytes = 16 * 1024;
    private static readonly TimeSpan closeTimeout = TimeSpan.FromSeconds(2);

    public async Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Request.Path != Path)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var remote = context.Connection.RemoteIpAddress;
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var buffer = new ArrayBufferWriter<byte>(ReceiveChunkBytes);

        (SandboxEntry Entry, string Version)? hello = null;
        var failure = await Attempt.RunAsync<HarnessProtocolException, OperationCanceledException, WebSocketException>(
            async () => hello = await ReceiveHelloAsync(socket, buffer, stopping.Token));
        if (failure is HarnessProtocolException refused)
        {
            LogRefused(logger, remote, refused.Message);
            await CloseAsync(socket, refused.Status, refused.Message);
        }
        else if (failure is OperationCanceledException && !stopping.IsCancellationRequested)
        {
            LogNoHello(logger, remote, HelloTimeout.TotalSeconds);
        }

        if (hello is not { Entry: var entry, Version: var version })
        {
            return;
        }

        if (!relay.TryAttachHarness(entry))
        {
            LogAlreadyConnected(logger, entry.Id, remote);
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "This sandbox's harness is already connected.");
            return;
        }

        try
        {
            LogConnected(logger, version, entry.Id, remote);
            var reason = await ServeAsync(socket, entry, buffer, stopping.Token);
            LogDisconnected(logger, entry.Id, reason);
        }
        finally
        {
            HarnessRelay.DetachHarness(entry);
        }
    }

    private async Task<(SandboxEntry Entry, string Version)> ReceiveHelloAsync(
        WebSocket socket,
        ArrayBufferWriter<byte> buffer,
        CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(HelloTimeout);
        var frame = await ReceiveFrameAsync(socket, buffer, limit.Token)
            ?? throw new HarnessProtocolException(WebSocketCloseStatus.NormalClosure, "The harness closed the connection before Hello.");
        if (frame.BodyCase != HarnessFrame.BodyOneofCase.Hello)
        {
            throw new HarnessProtocolException(WebSocketCloseStatus.PolicyViolation, $"The first frame must be Hello, not {frame.BodyCase}.");
        }

        var entry = relay.Authenticate(frame.Hello)
            ?? throw new HarnessProtocolException(WebSocketCloseStatus.PolicyViolation, "Hello named an unknown sandbox or the wrong token.");
        return (entry, frame.Hello.HarnessVersion);
    }

    private async Task<string> ServeAsync(
        WebSocket socket,
        SandboxEntry entry,
        ArrayBufferWriter<byte> buffer,
        CancellationToken stopping)
    {
        using var sendStop = CancellationTokenSource.CreateLinkedTokenSource(stopping, entry.Gone);
        using var receiveStop = new CancellationTokenSource();
        var sending = SendLoopAsync(socket, entry.Link.ToHarness.Reader, sendStop.Token);
        var receiving = ReceiveLoopAsync(socket, entry, buffer, receiveStop.Token);
        var first = await Task.WhenAny(sending, receiving);

        await sendStop.CancelAsync();
        var sendReason = await sending;
        if (first == receiving)
        {
            var received = await receiving;
            if (received.Status is { } status)
            {
                await CloseAsync(socket, status, received.Description);
            }

            return received.Reason;
        }

        string? reason = null;
        if (entry.Gone.IsCancellationRequested)
        {
            reason = "the sandbox was destroyed";
            await CloseAsync(socket, WebSocketCloseStatus.NormalClosure, "The sandbox was destroyed.");
        }
        else if (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            reason = "envmgr is shutting down";
            await CloseAsync(socket, WebSocketCloseStatus.EndpointUnavailable, "envmgr is shutting down.");
        }

        receiveStop.CancelAfter(closeTimeout);
        var closed = await receiving;
        return reason ?? (stopping.IsCancellationRequested ? closed.Reason : sendReason);
    }

    private static async Task<string> SendLoopAsync(
        WebSocket socket,
        ChannelReader<HarnessFrame> frames,
        CancellationToken cancellationToken)
    {
        var failure = await Attempt.RunAsync<OperationCanceledException, WebSocketException>(async () =>
        {
            while (await frames.WaitToReadAsync(cancellationToken))
            {
                while (frames.TryPeek(out var frame))
                {
                    await socket.SendAsync(frame.ToByteArray(), WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);
                    frames.TryRead(out _);
                }
            }
        });
        return failure switch
        {
            null => "the send queue closed",
            OperationCanceledException => "closing",
            _ => $"sending failed: {failure.Message}",
        };
    }

    private async Task<(string Reason, WebSocketCloseStatus? Status, string? Description)> ReceiveLoopAsync(
        WebSocket socket,
        SandboxEntry entry,
        ArrayBufferWriter<byte> buffer,
        CancellationToken cancellationToken)
    {
        var failure = await Attempt.RunAsync<HarnessProtocolException, OperationCanceledException, WebSocketException>(async () =>
        {
            while (await ReceiveFrameAsync(socket, buffer, cancellationToken) is { } frame)
            {
                relay.FromHarness(entry, frame);
            }
        });
        return failure switch
        {
            null => ("the harness closed the connection", WebSocketCloseStatus.NormalClosure, null),
            HarnessProtocolException broken => (broken.Message, broken.Status, broken.Message),
            OperationCanceledException => ("closing", null, null),
            _ => ($"receiving failed: {failure.Message}", null, null),
        };
    }

    private static async Task<HarnessFrame?> ReceiveFrameAsync(
        WebSocket socket,
        ArrayBufferWriter<byte> buffer,
        CancellationToken cancellationToken)
    {
        buffer.ResetWrittenCount();
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.GetMemory(ReceiveChunkBytes), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            buffer.Advance(result.Count);
            if (buffer.WrittenCount > MaxMessageBytes)
            {
                throw new HarnessProtocolException(WebSocketCloseStatus.MessageTooBig, "A message was over 4 MiB.");
            }
        }
        while (!result.EndOfMessage);

        if (result.MessageType != WebSocketMessageType.Binary)
        {
            throw new HarnessProtocolException(WebSocketCloseStatus.InvalidMessageType, "Only binary messages are allowed.");
        }

        var frame = new HarnessFrame();
        return Attempt.Run<InvalidProtocolBufferException>(() => frame.MergeFrom(buffer.WrittenSpan)) is null
            ? frame
            : throw new HarnessProtocolException(WebSocketCloseStatus.InvalidPayloadData, "A message wasn't a HarnessFrame.");
    }

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string? description)
    {
        using var timeout = new CancellationTokenSource(closeTimeout);
        await Attempt.RunAsync<WebSocketException, OperationCanceledException, InvalidOperationException>(
            () => socket.CloseOutputAsync(status, description, timeout.Token));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused a harness connection from {Remote}: {Reason}")]
    private static partial void LogRefused(ILogger logger, IPAddress? remote, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped a harness connection from {Remote}: no Hello within {Seconds} s")]
    private static partial void LogNoHello(ILogger logger, IPAddress? remote, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused a second harness connection for sandbox {SandboxId} from {Remote}")]
    private static partial void LogAlreadyConnected(ILogger logger, string sandboxId, IPAddress? remote);

    [LoggerMessage(Level = LogLevel.Information, Message = "Harness {Version} of sandbox {SandboxId} connected from {Remote}")]
    private static partial void LogConnected(ILogger logger, string version, string sandboxId, IPAddress? remote);

    [LoggerMessage(Level = LogLevel.Information, Message = "Harness of sandbox {SandboxId} disconnected: {Reason}")]
    private static partial void LogDisconnected(ILogger logger, string sandboxId, string reason);
}

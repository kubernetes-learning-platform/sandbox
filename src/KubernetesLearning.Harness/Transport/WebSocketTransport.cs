using System.Buffers;
using System.Globalization;
using System.Net.WebSockets;
using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Transport;

public sealed class WebSocketTransport(HarnessSettings settings, TimeProvider time) : IHarnessTransport
{
    public const int MaxMessageBytes = 4 * 1024 * 1024;
    public const int OutgoingCapacity = 256;

    private const int ReceiveChunkBytes = 16 * 1024;
    private static readonly TimeSpan keepAlive = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan stableAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan closeTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan connectTimeout = TimeSpan.FromSeconds(10);

    private readonly Backoff backoff = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), Random.Shared);

    public async Task RunAsync(
        Func<HarnessConnection, Task> onConnected,
        Func<HarnessFrame, HarnessConnection, Task> onFrame,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onConnected);
        ArgumentNullException.ThrowIfNull(onFrame);
        while (!cancellationToken.IsCancellationRequested)
        {
            var uptime = await ConnectAndServeAsync(onConnected, onFrame, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (uptime >= stableAfter)
            {
                backoff.Reset();
            }

            var delay = backoff.Next();
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"redialing envmgr in {delay.TotalSeconds:0.0} s"));
            if (!await Attempt.UnlessCancelledAsync(() => Task.Delay(delay, time, cancellationToken), cancellationToken))
            {
                return;
            }
        }
    }

    private async Task<TimeSpan> ConnectAndServeAsync(
        Func<HarnessConnection, Task> onConnected,
        Func<HarnessFrame, HarnessConnection, Task> onFrame,
        CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = keepAlive;
        socket.Options.KeepAliveTimeout = keepAlive;
        using var connectLimit = new CancellationTokenSource(connectTimeout, time);
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connectLimit.Token);
        var failure = await Attempt.RunAsync<OperationCanceledException, WebSocketException, HttpRequestException, IOException>(async () =>
        {
            await socket.ConnectAsync(settings.Url, connecting.Token);
            await SendFrameAsync(socket, HelloFrame(), connecting.Token);
        });
        switch (failure)
        {
            case null:
                break;
            case OperationCanceledException when cancellationToken.IsCancellationRequested:
                return TimeSpan.Zero;
            case OperationCanceledException:
                Log.Warn($"envmgr at {settings.Url} didn't answer within {connectTimeout.TotalSeconds:0} s");
                return TimeSpan.Zero;
            default:
                Log.Warn($"couldn't connect to envmgr at {settings.Url}: {failure.Message}");
                return TimeSpan.Zero;
        }

        Log.Info($"connected to envmgr at {settings.Url}");
        var connectedAt = time.GetTimestamp();
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var outgoing = Channel.CreateBounded<HarnessFrame>(new BoundedChannelOptions(OutgoingCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        var connection = new HarnessConnection(outgoing.Writer, closing.Token);

        var sending = SendLoopAsync(socket, outgoing.Reader, closing.Token);
        var receiving = ReceiveLoopAsync(socket, frame => onFrame(frame, connection), closing.Token);
        var reporting = onConnected(connection);
        var first = await Task.WhenAny(sending, receiving);

        await closing.CancelAsync();
        outgoing.Writer.TryComplete();
        var reason = await sending;
        if (first == receiving)
        {
            var received = await receiving;
            reason = received.Reason;
            if (received.Close is { } close)
            {
                await CloseAsync(socket, close, received.Description);
            }
        }

        socket.Abort();
        await receiving;
        await reporting;

        if (!cancellationToken.IsCancellationRequested)
        {
            Log.Warn($"connection to envmgr ended: {reason}");
        }

        return time.GetElapsedTime(connectedAt);
    }

    private HarnessFrame HelloFrame() => new()
    {
        Hello = new Hello
        {
            SandboxId = settings.SandboxId,
            Token = settings.Token,
            HarnessVersion = HarnessVersion.Current,
        },
    };

    private static async Task<string> SendLoopAsync(
        WebSocket socket,
        ChannelReader<HarnessFrame> outgoing,
        CancellationToken closing)
    {
        var failure = await Attempt.RunAsync<OperationCanceledException, WebSocketException>(async () =>
        {
            await foreach (var frame in outgoing.ReadAllAsync(closing))
            {
                await SendFrameAsync(socket, frame, closing);
            }
        });
        return failure switch
        {
            null => "the send queue closed",
            OperationCanceledException => "closing",
            _ => $"sending failed: {failure.Message}",
        };
    }

    private static async Task<(string Reason, WebSocketCloseStatus? Close, string? Description)> ReceiveLoopAsync(
        WebSocket socket,
        Func<HarnessFrame, Task> onFrame,
        CancellationToken closing)
    {
        (string Reason, WebSocketCloseStatus? Close, string? Description) ended = default;
        var failure = await Attempt.RunAsync<OperationCanceledException, WebSocketException>(
            async () => ended = await ReceiveUntilEndAsync(socket, onFrame, closing));
        return failure switch
        {
            null => ended,
            OperationCanceledException => ("closing", null, null),
            _ => ($"receiving failed: {failure.Message}", null, null),
        };
    }

    private static async Task<(string Reason, WebSocketCloseStatus? Close, string? Description)> ReceiveUntilEndAsync(
        WebSocket socket,
        Func<HarnessFrame, Task> onFrame,
        CancellationToken closing)
    {
        var buffer = new ArrayBufferWriter<byte>(ReceiveChunkBytes);
        while (true)
        {
            buffer.ResetWrittenCount();
            ValueWebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer.GetMemory(ReceiveChunkBytes), closing);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return ($"envmgr closed it ({socket.CloseStatus} {socket.CloseStatusDescription})", WebSocketCloseStatus.NormalClosure, null);
                }

                buffer.Advance(result.Count);
                if (buffer.WrittenCount > MaxMessageBytes)
                {
                    return ("a message from envmgr was too big", WebSocketCloseStatus.MessageTooBig, "Message too big");
                }
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Binary)
            {
                return ("envmgr sent a text message", WebSocketCloseStatus.InvalidMessageType, "Only binary frames");
            }

            var frame = new HarnessFrame();
            if (Attempt.Run<InvalidProtocolBufferException>(() => frame.MergeFrom(buffer.WrittenSpan)) is not null)
            {
                return ("envmgr sent something that isn't a HarnessFrame", WebSocketCloseStatus.InvalidPayloadData, "Not a HarnessFrame");
            }

            await onFrame(frame);
        }
    }

    private static async Task SendFrameAsync(WebSocket socket, HarnessFrame frame, CancellationToken cancellationToken) =>
        await socket.SendAsync(frame.ToByteArray(), WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string? description)
    {
        using var timeout = new CancellationTokenSource(closeTimeout);
        await Attempt.RunAsync<WebSocketException, OperationCanceledException>(
            () => socket.CloseOutputAsync(status, description, timeout.Token));
    }
}

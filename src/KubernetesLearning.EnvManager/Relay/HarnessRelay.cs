using Grpc.Core;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Relay;

public sealed partial class HarnessRelay(SandboxRegistry registry, IHostApplicationLifetime lifetime, ILogger<HarnessRelay> logger)
{
    public SandboxEntry? Authenticate(Hello hello)
    {
        ArgumentNullException.ThrowIfNull(hello);
        if (!SandboxIds.IsValid(hello.SandboxId)
            || registry.Find(hello.SandboxId) is not { } entry
            || entry.Gone.IsCancellationRequested)
        {
            return null;
        }

        return SandboxTokens.Matches(hello.Token, entry.TokenSha256) ? entry : null;
    }

    public bool TryAttachHarness(SandboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.Link.TryAttachHarness())
        {
            return false;
        }

        if (entry.Nodes.Count == 0)
        {
            registry.SetStatus(entry, SandboxPhase.Ready, "The harness is connected, and the sandbox has no nodes.");
        }

        return true;
    }

    public static void DetachHarness(SandboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        entry.Link.DetachHarness();
    }

    public void FromHarness(SandboxEntry entry, HarnessFrame frame)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(frame);
        if (!FrameDirections.IsFromHarness(frame.BodyCase))
        {
            LogWrongDirection(logger, frame.BodyCase, entry.Id);
            return;
        }

        if (frame.BodyCase == HarnessFrame.BodyOneofCase.ClusterStatus && PhaseOf(frame.ClusterStatus.Phase) is { } phase)
        {
            registry.SetStatus(entry, phase, frame.ClusterStatus.Message);
        }

        entry.Link.ToApi.Writer.TryWrite(frame);
    }

    public async Task RunApiAsync(
        SandboxEntry entry,
        IAsyncStreamReader<ConnectRequest> requests,
        IServerStreamWriter<ConnectResponse> responses,
        Func<Task> attached,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(responses);
        ArgumentNullException.ThrowIfNull(attached);

        var link = entry.Link;
        using var attachment = link.AttachApi();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, attachment.Replaced, entry.Gone, lifetime.ApplicationStopping);
        RpcException? invalid = null;
        try
        {
            await Attempt.UnlessCancelledAsync(
                async () =>
                {
                    await attachment.PreviousStopped.WaitAsync(stop.Token);
                    var dropped = link.TakeDropped();
                    if (dropped > 0)
                    {
                        LogDropped(logger, dropped, entry.Id);
                    }

                    await attached();
                    LogApiAttached(logger, entry.Id);
                    var reading = ReadFromApiAsync(link, requests, attachment.Reattach, stop);
                    try
                    {
                        await WriteToApiAsync(link, responses, stop.Token);
                    }
                    finally
                    {
                        await stop.CancelAsync();
                        invalid = await reading;
                    }
                },
                stop.Token);
        }
        finally
        {
            attachment.MarkStopped();
            link.DetachApi(attachment);
            LogApiDetached(logger, entry.Id);
        }

        if (invalid is not null)
        {
            throw invalid;
        }

        if (attachment.Replaced.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.Aborted, "A newer Connect for this sandbox replaced this one."));
        }

        if (entry.Gone.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "The sandbox was destroyed."));
        }

        if (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "envmgr is shutting down."));
        }
    }

    private static async Task<RpcException?> ReadFromApiAsync(
        RelayLink link,
        IAsyncStreamReader<ConnectRequest> requests,
        bool reattach,
        CancellationTokenSource stop)
    {
        RpcException? invalid = null;
        await Attempt.RunAsync<OperationCanceledException, IOException, InvalidOperationException, RpcException>(async () =>
        {
            if (reattach)
            {
                await link.ToHarness.Writer.WriteAsync(new HarnessFrame { SnapshotRequest = new SnapshotRequest() }, stop.Token);
            }

            while (invalid is null && await requests.MoveNext(stop.Token))
            {
                var frame = requests.Current.Frame;
                if (frame is not null && FrameDirections.IsForHarness(frame.BodyCase))
                {
                    await link.ToHarness.Writer.WriteAsync(frame, stop.Token);
                    continue;
                }

                invalid = new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    $"{frame?.BodyCase.ToString() ?? "An empty request"} isn't a frame for the harness."));
                await stop.CancelAsync();
            }
        });
        return invalid;
    }

    private static async Task WriteToApiAsync(
        RelayLink link,
        IServerStreamWriter<ConnectResponse> responses,
        CancellationToken stop) =>
        await Attempt.RunAsync<OperationCanceledException, IOException, InvalidOperationException, RpcException>(async () =>
        {
            await foreach (var frame in link.ToApi.Reader.ReadAllAsync(stop))
            {
                await responses.WriteAsync(new ConnectResponse { Frame = frame }, stop);
            }
        });

    private static SandboxPhase? PhaseOf(ClusterPhase phase) => phase switch
    {
        ClusterPhase.Booting or ClusterPhase.NodesUp or ClusterPhase.ControlPlaneReady => SandboxPhase.Booting,
        ClusterPhase.Ready => SandboxPhase.Ready,
        ClusterPhase.Failed => SandboxPhase.Failed,
        _ => null,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped {Body} from the harness of sandbox {SandboxId}: it isn't a frame for api")]
    private static partial void LogWrongDirection(ILogger logger, HarnessFrame.BodyOneofCase body, string sandboxId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped the oldest {Count} frames for api of sandbox {SandboxId} while no Connect read them")]
    private static partial void LogDropped(ILogger logger, long count, string sandboxId);

    [LoggerMessage(Level = LogLevel.Information, Message = "api attached to sandbox {SandboxId}")]
    private static partial void LogApiAttached(ILogger logger, string sandboxId);

    [LoggerMessage(Level = LogLevel.Information, Message = "api detached from sandbox {SandboxId}")]
    private static partial void LogApiDetached(ILogger logger, string sandboxId);
}

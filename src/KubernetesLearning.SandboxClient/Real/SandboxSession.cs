using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Google.Protobuf;
using Grpc.Core;
using KubernetesLearning.SandboxClient.Terminals;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Real;

public sealed class SandboxSession : ISandboxSession
{
    public const int OutgoingCapacity = 256;
    public static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ReplyLimit = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan ShortReplyLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan stableAfter = TimeSpan.FromSeconds(30);

    private readonly EnvironmentManagerClient client;
    private readonly TimeProvider time;
    private readonly Channel<HarnessFrame> frames =
        Channel.CreateUnbounded<HarnessFrame>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<string, PendingExec> pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<SandboxReply>> replies = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly TaskCompletionSource firstAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Backoff backoff = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), Random.Shared);
    private readonly Task run;
    private readonly Dictionary<string, SandboxTerminal> terminals = new(StringComparer.Ordinal);
    private readonly EarlyOutput earlyOutput = new();
    private Task<Error?>? leftoversHungUp;
    private ChannelWriter<HarnessFrame>? outgoing;
    private SandboxLink link = SandboxLink.Reconnecting;
    private uint reconnectAttempt;
    private string downReason = "The link to the sandbox isn't up yet.";
    private Error? gone;
    private bool snapshotPending = true;
    private DateTimeOffset? lastStateAt;
    private int disposed;

    public SandboxSession(string sandboxId, EnvironmentManagerClient client, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);
        ArgumentNullException.ThrowIfNull(client);
        SandboxId = sandboxId;
        this.client = client;
        this.time = time ?? TimeProvider.System;
        run = Task.Run(() => RunAsync(stopping.Token));
    }

    public string SandboxId { get; }

    public IAsyncEnumerable<HarnessFrame> State => frames.Reader.ReadAllAsync();

    public SandboxLink Link
    {
        get
        {
            lock (gate)
            {
                return link;
            }
        }
    }

    public event EventHandler<LinkChangedEventArgs>? LinkChanged;

    public async Task<ExecResult> ExecAsync(Target target, IReadOnlyList<string> argv, Actor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(argv);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        var request = new ExecRequest { RequestId = Guid.NewGuid().ToString(), Target = target.Clone(), Actor = actor };
        request.Argv.AddRange(argv);
        if (actor == Actor.Unspecified)
        {
            return Failed(request.RequestId, Fail(ErrorCode.InvalidArgument, "The command has no actor."));
        }

        var exec = new PendingExec(request.RequestId);
        ChannelWriter<HarnessFrame> writer;
        lock (gate)
        {
            if (gone is not null)
            {
                return Failed(request.RequestId, gone);
            }

            if (link != SandboxLink.Live || outgoing is null)
            {
                return Failed(request.RequestId, Fail(ErrorCode.Unavailable, downReason, retryable: true));
            }

            writer = outgoing;
            pending[request.RequestId] = exec;
        }

        try
        {
            if (await Attempt.RunAsync<ChannelClosedException>(
                () => writer.WriteAsync(new HarnessFrame { Exec = request }, cancellationToken).AsTask()).ConfigureAwait(false) is not null)
            {
                return Failed(request.RequestId, Fail(ErrorCode.Unavailable, "The link to the sandbox dropped before the command was sent.", retryable: true));
            }

            var answered = exec.Result.WaitAsync(ReplyLimit, time, cancellationToken);
            return await Attempt.RunAsync<TimeoutException>(() => answered).ConfigureAwait(false) is null
                ? await answered.ConfigureAwait(false)
                : Failed(request.RequestId, Fail(
                    ErrorCode.Unavailable,
                    string.Create(CultureInfo.InvariantCulture, $"The sandbox didn't answer within {ReplyLimit.TotalSeconds:0} s. The command may have run."),
                    retryable: true));
        }
        finally
        {
            pending.TryRemove(new KeyValuePair<string, PendingExec>(request.RequestId, exec));
        }
    }

    public async Task<TerminalOpenResult> OpenTerminalAsync(
        string terminalId, Target target, uint cols, uint rows, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(terminalId);
        lock (gate)
        {
            leftoversHungUp ??= Task.FromResult<Error?>(null);
        }

        var opened = await OpenAsync(terminalId, target, cols, rows, cancellationToken).ConfigureAwait(false);
        if (opened.Terminal is not SandboxTerminal terminal)
        {
            return opened;
        }

        if (await terminal.ResizeAsync(cols, rows, cancellationToken).ConfigureAwait(false) is { } problem)
        {
            terminal.Close(SandboxTerminal.HungUp);
            return new TerminalOpenResult(null, problem);
        }

        return opened;
    }

    public Task<TerminalOpenResult> OpenTerminalAsync(Target target, uint cols, uint rows, CancellationToken cancellationToken = default) =>
        OpenAsync(Guid.NewGuid().ToString(), target, cols, rows, cancellationToken);

    public async Task<CheckRunResult> CheckAsync(IReadOnlyList<CheckSpec> checks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var request = new CheckRequest { RequestId = Guid.NewGuid().ToString(), Checks = { checks.Select(check => check.Clone()) } };
        var reply = await RequestAsync(
            request.RequestId, new HarnessFrame { Check = request }, ShortReplyLimit, cancellationToken).ConfigureAwait(false);
        return new CheckRunResult(reply.Frame?.CheckResults.Results ?? [], reply.Error);
    }

    public async Task<ApplyResult> ApplyAsync(string yaml, Actor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var request = new ApplyRequest { RequestId = Guid.NewGuid().ToString(), Yaml = yaml, Actor = actor };
        if (actor == Actor.Unspecified)
        {
            return new ApplyResult { RequestId = request.RequestId, Error = Fail(ErrorCode.InvalidArgument, "The apply has no actor.") };
        }

        var reply = await RequestAsync(
            request.RequestId, new HarnessFrame { Apply = request }, ReplyLimit, cancellationToken).ConfigureAwait(false);
        return reply.Frame?.ApplyResult ?? new ApplyResult { RequestId = request.RequestId, Error = reply.Error };
    }

    public async Task<ManifestResult> ReadManifestAsync(string entityId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entityId);
        var request = new ManifestRead { RequestId = Guid.NewGuid().ToString(), EntityId = entityId };
        var reply = await RequestAsync(
            request.RequestId, new HarnessFrame { ManifestRead = request }, ShortReplyLimit, cancellationToken).ConfigureAwait(false);
        return reply.Frame?.ManifestResult ?? new ManifestResult { RequestId = request.RequestId, Error = reply.Error };
    }

    public async Task RequestSnapshotAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        ChannelWriter<HarnessFrame> writer;
        lock (gate)
        {
            if (link != SandboxLink.Live || outgoing is null)
            {
                return;
            }

            writer = outgoing;
            snapshotPending = true;
        }

        await Attempt.RunAsync<ChannelClosedException>(
            () => writer.WriteAsync(new HarnessFrame { SnapshotRequest = new SnapshotRequest() }, cancellationToken).AsTask()).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        await stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            await run.ConfigureAwait(false);
        }
        finally
        {
            frames.Writer.TryComplete();
            FailPending(Fail(ErrorCode.Unavailable, "The session was closed.", retryable: true));
            CloseTerminals(null);
            stopping.Dispose();
        }
    }

    internal Task WaitForFirstAttemptAsync(CancellationToken cancellationToken) => firstAttempt.Task.WaitAsync(cancellationToken);

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Attempt.UnlessCancelledAsync(() => KeepConnectedAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            firstAttempt.TrySetResult();
        }
    }

    private async Task KeepConnectedAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var uptime = await ConnectAndServeAsync(cancellationToken).ConfigureAwait(false);
            firstAttempt.TrySetResult();
            if (Volatile.Read(ref gone) is not null)
            {
                return;
            }

            if (uptime >= stableAfter)
            {
                backoff.Reset();
            }

            await Task.Delay(backoff.Next(), time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<TimeSpan> ConnectAndServeAsync(CancellationToken cancellationToken)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var call = client.Connect(SandboxId, connection.Token);
        var refused = await Attempt.RunAsync<RpcException, TimeoutException>(
            () => call.ResponseHeadersAsync.WaitAsync(ConnectLimit, time, cancellationToken)).ConfigureAwait(false);
        if (refused is RpcException answer)
        {
            Down(answer, cancellationToken);
            return TimeSpan.Zero;
        }

        if (refused is not null)
        {
            Down(string.Create(CultureInfo.InvariantCulture, $"envmgr at {client.Host} didn't answer within {ConnectLimit.TotalSeconds:0} s."), cancellationToken);
            return TimeSpan.Zero;
        }

        var connectedAt = time.GetTimestamp();
        var queue = Channel.CreateBounded<HarnessFrame>(
            new BoundedChannelOptions(OutgoingCapacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        LinkChangedEventArgs live;
        lock (gate)
        {
            outgoing = queue.Writer;
            snapshotPending = true;
            link = SandboxLink.Live;
            reconnectAttempt = 0;
            live = new LinkChangedEventArgs(link, 0, lastStateAt);
        }

        LinkChanged?.Invoke(this, live);
        firstAttempt.TrySetResult();
        var sending = SendLoopAsync(call.RequestStream, queue.Reader, connection.Token);
        var receiving = ReceiveLoopAsync(call.ResponseStream, connection.Token);
        await Task.WhenAny(sending, receiving).ConfigureAwait(false);

        lock (gate)
        {
            outgoing = null;
        }

        queue.Writer.TryComplete();
        await connection.CancelAsync().ConfigureAwait(false);
        await sending.ConfigureAwait(false);
        var failure = await receiving.ConfigureAwait(false);
        if (failure is null)
        {
            Down("envmgr ended the Connect stream.", cancellationToken);
        }
        else
        {
            Down(failure, cancellationToken);
        }

        return time.GetElapsedTime(connectedAt);
    }

    private static async Task SendLoopAsync(
        IClientStreamWriter<ConnectRequest> requests,
        ChannelReader<HarnessFrame> queue,
        CancellationToken cancellationToken) =>
        await Attempt.RunAsync<OperationCanceledException, RpcException, InvalidOperationException, IOException>(async () =>
        {
            await foreach (var frame in queue.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await requests.WriteAsync(new ConnectRequest { Frame = frame }, cancellationToken).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

    private async Task<RpcException?> ReceiveLoopAsync(IAsyncStreamReader<ConnectResponse> responses, CancellationToken cancellationToken) =>
        await Attempt.RunAsync<RpcException, OperationCanceledException, IOException, InvalidOperationException>(async () =>
        {
            while (await responses.MoveNext(cancellationToken).ConfigureAwait(false))
            {
                if (responses.Current.Frame is { } frame)
                {
                    Dispatch(frame);
                }
            }
        }).ConfigureAwait(false) as RpcException;

    private void Dispatch(HarnessFrame frame)
    {
        switch (frame.BodyCase)
        {
            case HarnessFrame.BodyOneofCase.ExecOutput:
                if (pending.TryGetValue(frame.ExecOutput.RequestId, out var running))
                {
                    running.Append(frame.ExecOutput);
                }

                break;
            case HarnessFrame.BodyOneofCase.ExecExit:
                if (pending.TryRemove(frame.ExecExit.RequestId, out var finished))
                {
                    finished.Complete(frame.ExecExit);
                }

                break;
            case HarnessFrame.BodyOneofCase.PtyOutput:
                Append(frame.PtyOutput);
                break;
            case HarnessFrame.BodyOneofCase.PtyClosed:
                TerminalOf(frame.PtyClosed.PtyId)?.Close(frame.PtyClosed.ExitCode);
                break;
            case HarnessFrame.BodyOneofCase.CheckResults:
                Answer(frame.CheckResults.RequestId, frame);
                break;
            case HarnessFrame.BodyOneofCase.ApplyResult:
                Answer(frame.ApplyResult.RequestId, frame);
                break;
            case HarnessFrame.BodyOneofCase.ManifestResult:
                Answer(frame.ManifestResult.RequestId, frame);
                break;
            case HarnessFrame.BodyOneofCase.Snapshot:
                lock (gate)
                {
                    snapshotPending = false;
                    Push(frame);
                }

                break;
            case HarnessFrame.BodyOneofCase.Diff or HarnessFrame.BodyOneofCase.ClusterEvent:
                lock (gate)
                {
                    if (!snapshotPending)
                    {
                        Push(frame);
                    }
                }

                break;
            case HarnessFrame.BodyOneofCase.ClusterStatus:
                lock (gate)
                {
                    Push(frame);
                }

                break;
            default:
                break;
        }
    }

    private void Push(HarnessFrame frame)
    {
        if (frames.Writer.TryWrite(frame))
        {
            lastStateAt = time.GetUtcNow();
        }
    }

    private void Down(RpcException exception, CancellationToken cancellationToken)
    {
        Down($"{exception.StatusCode}: {exception.Status.Detail}", cancellationToken);
        if (exception.StatusCode is not (StatusCode.NotFound or StatusCode.InvalidArgument))
        {
            return;
        }

        var error = Fail(
            exception.StatusCode == StatusCode.NotFound ? ErrorCode.NotFound : ErrorCode.InvalidArgument,
            exception.Status.Detail);
        lock (gate)
        {
            gone = error;
            downReason = error.Message;
        }

        FailPending(error);
        CloseTerminals(SandboxTerminal.HungUp);
        frames.Writer.TryComplete();
    }

    private void Down(string reason, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        LinkChangedEventArgs changed;
        lock (gate)
        {
            downReason = $"The link to the sandbox is down: {reason}";
            link = SandboxLink.Reconnecting;
            reconnectAttempt++;
            changed = new LinkChangedEventArgs(link, reconnectAttempt, lastStateAt);
        }

        LinkChanged?.Invoke(this, changed);
    }

    private async Task<TerminalOpenResult> OpenAsync(string terminalId, Target target, uint cols, uint rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if ((LinkProblem() ?? TerminalSize.Check(cols, rows)) is { } refused)
        {
            return new TerminalOpenResult(null, refused);
        }

        if (await HangUpLeftoversAsync(cancellationToken).ConfigureAwait(false) is { } unsent)
        {
            return new TerminalOpenResult(null, unsent);
        }

        var opened = new SandboxTerminal(terminalId, SendAsync);
        if (Add(opened) is { } full)
        {
            return new TerminalOpenResult(null, full);
        }

        var frame = new HarnessFrame { PtyOpen = new PtyOpen { PtyId = opened.Id, Cols = cols, Rows = rows, Target = target.Clone() } };
        Error? problem = null;
        try
        {
            problem = await SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            opened.Close(SandboxTerminal.HungUp);
            throw;
        }

        if (problem is not null)
        {
            opened.Close(SandboxTerminal.HungUp);
            return new TerminalOpenResult(null, problem);
        }

        return new TerminalOpenResult(opened, null);
    }

    private async Task<Error?> HangUpLeftoversAsync(CancellationToken cancellationToken)
    {
        Task<Error?> sending;
        lock (gate)
        {
            sending = leftoversHungUp ??= SendAsync(new HarnessFrame { PtyClose = new PtyClose() }, CancellationToken.None);
        }

        var problem = await sending.WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (gate)
        {
            if (problem is not null && leftoversHungUp == sending)
            {
                leftoversHungUp = null;
            }
        }

        return problem;
    }

    private Error? Add(SandboxTerminal opened)
    {
        lock (gate)
        {
            foreach (var closed in terminals.Values.Where(terminal => !terminal.IsOpen).ToList())
            {
                terminals.Remove(closed.Id);
            }

            if (terminals.ContainsKey(opened.Id))
            {
                return TerminalLimits.AlreadyOpen;
            }

            if (terminals.Count >= TerminalLimits.MaxOpen)
            {
                return TerminalLimits.Reached;
            }

            terminals.Add(opened.Id, opened);
            earlyOutput.MoveTo(opened);
            return null;
        }
    }

    private void Append(PtyOutput output)
    {
        lock (gate)
        {
            if (terminals.TryGetValue(output.PtyId, out var terminal))
            {
                terminal.Append(output.Data);
            }
            else
            {
                earlyOutput.Add(output.PtyId, output.Data);
            }
        }
    }

    private SandboxTerminal? TerminalOf(string id)
    {
        lock (gate)
        {
            return terminals.GetValueOrDefault(id);
        }
    }

    private void CloseTerminals(int? exitCode)
    {
        lock (gate)
        {
            foreach (var terminal in terminals.Values)
            {
                terminal.Close(exitCode);
            }
        }
    }

    private Error? LinkProblem()
    {
        lock (gate)
        {
            return gone is not null ? gone.Clone()
                : link != SandboxLink.Live || outgoing is null ? Fail(ErrorCode.Unavailable, downReason, retryable: true)
                : null;
        }
    }

    private async Task<Error?> SendAsync(HarnessFrame frame, CancellationToken cancellationToken)
    {
        ChannelWriter<HarnessFrame> writer;
        lock (gate)
        {
            if (LinkProblem() is { } problem)
            {
                return problem;
            }

            writer = outgoing!;
        }

        return await Attempt.RunAsync<ChannelClosedException>(() => writer.WriteAsync(frame, cancellationToken).AsTask()).ConfigureAwait(false) is null
            ? null
            : Fail(ErrorCode.Unavailable, "The link to the sandbox dropped.", retryable: true);
    }

    private async Task<SandboxReply> RequestAsync(string requestId, HarnessFrame request, TimeSpan limit, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var reply = new TaskCompletionSource<SandboxReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        replies[requestId] = reply;
        try
        {
            if (await SendAsync(request, cancellationToken).ConfigureAwait(false) is { } unsent)
            {
                return new SandboxReply(null, unsent);
            }

            var answered = reply.Task.WaitAsync(limit, time, cancellationToken);
            return await Attempt.RunAsync<TimeoutException>(() => answered).ConfigureAwait(false) is null
                ? await answered.ConfigureAwait(false)
                : new SandboxReply(null, Fail(
                    ErrorCode.Unavailable,
                    string.Create(CultureInfo.InvariantCulture, $"The sandbox didn't answer within {limit.TotalSeconds:0} s."),
                    retryable: true));
        }
        finally
        {
            replies.TryRemove(requestId, out _);
        }
    }

    private void Answer(string requestId, HarnessFrame frame)
    {
        if (replies.TryRemove(requestId, out var reply))
        {
            reply.TrySetResult(new SandboxReply(frame, null));
        }
    }

    private void FailPending(Error error)
    {
        foreach (var reply in replies.Values)
        {
            reply.TrySetResult(new SandboxReply(null, error.Clone()));
        }

        foreach (var exec in pending.Values)
        {
            exec.Fail(error);
        }
    }

    private static ExecResult Failed(string requestId, Error error) =>
        new(ByteString.Empty, ByteString.Empty, new ExecExit { RequestId = requestId, Error = error.Clone() });

    private static Error Fail(ErrorCode code, string message, bool retryable = false) =>
        new() { Code = code, Message = message, Retryable = retryable };
}

using System.ComponentModel;
using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Terminals;

public sealed class Terminal : IDisposable
{
    public const int ChunkBytes = 16 * 1024;
    public const int HungUp = 129;

    private const int InputCapacity = 256;
    private static readonly TimeSpan pollLimit = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan fullChunkPause = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan inputRetry = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan drainLimit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan exitLimit = TimeSpan.FromSeconds(2);

    private readonly Channel<ByteString> input = Channel.CreateBounded<ByteString>(
        new BoundedChannelOptions(InputCapacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly CancellationTokenSource closing = new();
    private readonly PtyProcess process;
    private readonly CurrentConnection connection;
    private readonly TimeProvider time;
    private readonly CancellationToken stopping;

    public Terminal(string id, PtyProcess process, CurrentConnection connection, TimeProvider time, CancellationToken stopping)
    {
        Id = id;
        this.process = process;
        this.connection = connection;
        this.time = time;
        this.stopping = stopping;
        Finished = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public string Id { get; }

    public Task Finished { get; }

    public bool IsOpen => !closing.IsCancellationRequested;

    public void Write(ByteString data) => input.Writer.TryWrite(data);

    public void Resize(ushort cols, ushort rows)
    {
        if (Attempt.Run<Win32Exception, ObjectDisposedException>(() => process.Resize(cols, rows)) is { } failure)
        {
            Log.Warn($"terminal {Id}: couldn't resize: {failure.Message}");
        }
    }

    public void HangUp() => Attempt.Run<ObjectDisposedException>(closing.Cancel);

    public void Dispose() => closing.Dispose();

    private void Run()
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(closing.Token, stopping);
        var writing = Task.Run(() => PumpInputAsync(either.Token), CancellationToken.None);
        Attempt.Run<OperationCanceledException>(() => PumpOutput(either.Token));
        closing.Cancel();
        process.Dispose();
        writing.GetAwaiter().GetResult();

        var code = WaitForExit() ?? HungUp;
        Log.Info($"terminal {Id}: closed with {code}");
        Attempt.Run<OperationCanceledException>(() => Send(new HarnessFrame { PtyClosed = new PtyClosed { PtyId = Id, ExitCode = code } }, stopping));
        while (process.ExitCode() is null && !stopping.IsCancellationRequested)
        {
            Thread.Sleep(exitLimit);
        }
    }

    private void PumpOutput(CancellationToken cancellationToken)
    {
        var buffer = new byte[ChunkBytes];
        long? exitedAt = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = process.Read(buffer, pollLimit);
            if (read > 0)
            {
                Send(
                    new HarnessFrame { PtyOutput = new PtyOutput { PtyId = Id, Data = ByteString.CopyFrom(buffer, 0, read) } },
                    cancellationToken);
            }

            if (read < 0 || (read == 0 && exitedAt is not null) || (exitedAt is { } since && time.GetElapsedTime(since) > drainLimit))
            {
                return;
            }

            if (exitedAt is null && process.ExitCode() is not null)
            {
                exitedAt = time.GetTimestamp();
            }

            if (read == buffer.Length)
            {
                Thread.Sleep(fullChunkPause);
            }
        }
    }

    private async Task PumpInputAsync(CancellationToken cancellationToken) =>
        await Attempt.RunAsync<OperationCanceledException, ObjectDisposedException>(async () =>
        {
            await foreach (var data in input.Reader.ReadAllAsync(cancellationToken))
            {
                var rest = data.Memory;
                while (!rest.IsEmpty)
                {
                    var written = process.Write(rest.Span);
                    if (written < 0)
                    {
                        return;
                    }

                    rest = rest[written..];
                    if (written == 0)
                    {
                        await Task.Delay(inputRetry, time, cancellationToken);
                    }
                }
            }
        });

    private int? WaitForExit()
    {
        var started = time.GetTimestamp();
        while (time.GetElapsedTime(started) < exitLimit)
        {
            if (process.ExitCode() is { } code)
            {
                return code;
            }

            Thread.Sleep(inputRetry);
        }

        return null;
    }

    private void Send(HarnessFrame frame, CancellationToken cancellationToken) =>
        connection.SendAsync(frame, cancellationToken).GetAwaiter().GetResult();
}

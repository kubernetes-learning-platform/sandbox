using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.SandboxClient.Terminals;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Real;

internal sealed class SandboxTerminal(string id, Func<HarnessFrame, CancellationToken, Task<Error?>> send) : ISandboxTerminal
{
    public const int OutputCapacity = 1024;
    public const int HungUp = 129;

    private const int InputChunkBytes = 16 * 1024;

    private readonly Channel<ByteString> output = Channel.CreateBounded<ByteString>(
        new BoundedChannelOptions(OutputCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly Lock gate = new();
    private bool closed;
    private int? exitCode;

    public string Id { get; } = id;

    public IAsyncEnumerable<ByteString> Output => output.Reader.ReadAllAsync();

    public bool IsOpen
    {
        get
        {
            lock (gate)
            {
                return !closed;
            }
        }
    }

    public int? ExitCode
    {
        get
        {
            lock (gate)
            {
                return exitCode;
            }
        }
    }

    public async Task<Error?> WriteAsync(ByteString data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        cancellationToken.ThrowIfCancellationRequested();
        for (var start = 0; start < data.Length; start += InputChunkBytes)
        {
            var chunk = ByteString.CopyFrom(data.Span[start..Math.Min(start + InputChunkBytes, data.Length)]);
            var frame = new HarnessFrame { PtyInput = new PtyInput { PtyId = Id, Data = chunk } };
            if (await SendAsync(frame, cancellationToken).ConfigureAwait(false) is { } problem)
            {
                return problem;
            }
        }

        return Problem();
    }

    public async Task<Error?> ResizeAsync(uint cols, uint rows, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var frame = new HarnessFrame { PtyResize = new PtyResize { PtyId = Id, Cols = cols, Rows = rows } };
        return TerminalSize.Check(cols, rows) ?? await SendAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Error?> CloseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsOpen)
        {
            return null;
        }

        var problem = await send(new HarnessFrame { PtyClose = new PtyClose { PtyId = Id } }, cancellationToken).ConfigureAwait(false);
        if (problem is null)
        {
            Close(HungUp);
        }

        return problem;
    }

    public void Append(ByteString data) => output.Writer.TryWrite(data);

    public void Close(int? code)
    {
        lock (gate)
        {
            if (closed)
            {
                return;
            }

            closed = true;
            exitCode = code;
        }

        output.Writer.TryComplete();
    }

    private async Task<Error?> SendAsync(HarnessFrame frame, CancellationToken cancellationToken) =>
        Problem() ?? await send(frame, cancellationToken).ConfigureAwait(false);

    private Error? Problem()
    {
        lock (gate)
        {
            return closed ? new Error { Code = ErrorCode.NotFound, Message = "The terminal is closed." } : null;
        }
    }
}

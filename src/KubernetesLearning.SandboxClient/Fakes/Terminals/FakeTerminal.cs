using System.Text;
using System.Threading.Channels;
using Google.Protobuf;
using KubernetesLearning.SandboxClient.Terminals;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Terminals;

internal sealed class FakeTerminal : ISandboxTerminal
{
    private const int LineLimit = 4096;
    private const int HungUp = 129;
    private const int ConnectionLost = 255;
    private const string EraseOne = "\b \b";
    private const string ClearScreen = "\e[H\e[2J";

    private readonly Channel<ByteString> output =
        Channel.CreateUnbounded<ByteString>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock gate = new();
    private readonly Decoder decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder line = new();
    private readonly FakeShell shell;
    private readonly Func<Error?> linkProblem;
    private readonly CancellationTokenRegistration sessionClosed;
    private EscapeState escape;
    private bool afterReturn;
    private bool closed;
    private int? exitCode;
    private uint cols;
    private uint rows;

    public FakeTerminal(FakeShell shell, Func<Error?> linkProblem, uint cols, uint rows, CancellationToken sessionClosing)
    {
        this.shell = shell;
        this.linkProblem = linkProblem;
        this.cols = cols;
        this.rows = rows;
        Send(FakeShell.Greeting + shell.Prompt);
        sessionClosed = sessionClosing.Register(() => Close(null));
    }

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

    public Task<Error?> WriteAsync(ByteString data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (Problem() is { } problem)
            {
                return Task.FromResult<Error?>(problem);
            }

            var typed = new char[decoder.GetCharCount(data.Span, flush: false)];
            decoder.GetChars(data.Span, typed, flush: false);
            var reply = new StringBuilder();
            foreach (var key in typed)
            {
                Accept(key, reply);
                if (exitCode is not null)
                {
                    break;
                }
            }

            if (reply.Length > 0)
            {
                Send(reply.ToString());
            }

            if (exitCode is { } code)
            {
                Close(code);
            }
        }

        return Task.FromResult<Error?>(null);
    }

    public Task<Error?> ResizeAsync(uint cols, uint rows, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if ((Problem() ?? TerminalSize.Check(cols, rows)) is { } problem)
            {
                return Task.FromResult<Error?>(problem);
            }

            this.cols = cols;
            this.rows = rows;
        }

        return Task.FromResult<Error?>(null);
    }

    public Task<Error?> CloseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var problem = IsOpen ? linkProblem() : null;
        if (problem is null)
        {
            Close(HungUp);
        }

        return Task.FromResult(problem);
    }

    public void LoseNode()
    {
        lock (gate)
        {
            if (!closed)
            {
                Send("\nclient_loop: send disconnect: Broken pipe\n");
                Close(ConnectionLost);
            }
        }
    }

    private Error? Problem() => closed
        ? new Error { Code = ErrorCode.NotFound, Message = "The terminal is closed." }
        : linkProblem();

    private void Accept(char key, StringBuilder reply)
    {
        if (InEscape(key))
        {
            return;
        }

        var secondHalfOfReturn = key == '\n' && afterReturn;
        afterReturn = key == '\r';
        switch (key)
        {
            case '\r':
            case '\n' when !secondHalfOfReturn:
                Enter(reply);
                break;
            case '\x7f' or '\b':
                Erase(reply);
                break;
            case '\x03':
                line.Clear();
                reply.Append("^C\n").Append(shell.Prompt);
                break;
            case '\x04' when line.Length == 0:
                var end = shell.LogOut(0);
                reply.Append(end.Output);
                exitCode = end.ExitCode;
                break;
            case '\x0c':
                reply.Append(ClearScreen).Append(shell.Prompt).Append(line);
                break;
            case '\x15':
                while (line.Length > 0)
                {
                    Erase(reply);
                }

                break;
            default:
                if (!char.IsControl(key) && line.Length < LineLimit)
                {
                    line.Append(key);
                    reply.Append(key);
                }

                break;
        }
    }

    private bool InEscape(char key)
    {
        var inside = escape != EscapeState.None || key == '\e';
        escape = escape switch
        {
            _ when key == '\e' => EscapeState.Started,
            EscapeState.Started when key == '[' => EscapeState.ControlSequence,
            EscapeState.Started when key == 'O' => EscapeState.FunctionKey,
            EscapeState.ControlSequence when key is < '@' or > '~' => EscapeState.ControlSequence,
            _ => EscapeState.None,
        };
        return inside;
    }

    private void Enter(StringBuilder reply)
    {
        var result = shell.Run(line.ToString(), cols, rows);
        line.Clear();
        reply.Append('\n').Append(result.Output);
        exitCode = result.ExitCode;
        if (exitCode is null)
        {
            reply.Append(shell.Prompt);
        }
    }

    private void Erase(StringBuilder reply)
    {
        if (line.Length == 0)
        {
            return;
        }

        line.Length -= char.IsLowSurrogate(line[^1]) && line.Length > 1 ? 2 : 1;
        reply.Append(EraseOne);
    }

    private void Send(string text) =>
        output.Writer.TryWrite(ByteString.CopyFromUtf8(text.ReplaceLineEndings("\r\n")));

    private void Close(int? code)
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

        sessionClosed.Unregister();
        output.Writer.TryComplete();
    }
}

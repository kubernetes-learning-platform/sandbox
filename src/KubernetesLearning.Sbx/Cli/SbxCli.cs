using System.Globalization;
using Grpc.Core;
using KubernetesLearning.SandboxClient;
using KubernetesLearning.SandboxClient.Real;
using KubernetesLearning.V1;

namespace KubernetesLearning.Sbx.Cli;

public static class SbxCli
{
    public const string DefaultHost = "http://127.0.0.1:7070";
    public const int UsageError = 2;
    public const int Failure = 125;
    public const int Interrupted = 130;

    public const string Usage = """
        Usage: sbx [--host <url>] <command>

        Commands:
          create                  Create a sandbox and print its ID
          list                    List the sandboxes
          watch <id>              Print a sandbox's status changes until it's destroyed
          topology <id>           Print a sandbox's cluster and every change to it
          shell <id> [--node <name>]
                                  Open a terminal as the learner, on the workstation or a node;
                                  it ends when the shell exits
          exec <id> [--node <name>] [--every <seconds>] [--] <command> [<args>...]
                                  Run a command on the workstation, or on a node
          destroy <id>            Destroy a sandbox

        --host is envmgr's gRPC address, http://127.0.0.1:7070 by default.
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        try
        {
            var (host, rest) = ParseHost(args);
            if (rest.Count == 0)
            {
                await error.WriteLineAsync(Usage);
                return UsageError;
            }

            if (rest[0] is "-h" or "--help" or "help")
            {
                await output.WriteLineAsync(Usage);
                return 0;
            }

            using var client = new EnvironmentManagerClient(host);
            return rest[0] switch
            {
                "create" when NoArguments(rest) => await CreateAsync(client, output, cancellationToken),
                "list" when NoArguments(rest) => await ListAsync(client, output, cancellationToken),
                "watch" => await WatchAsync(client, SandboxIdOf(rest), output, cancellationToken),
                "destroy" => await DestroyAsync(client, SandboxIdOf(rest), output, cancellationToken),
                "topology" => await TopologyAsync(host, SandboxIdOf(rest), output, error, cancellationToken),
                "shell" => await ShellAsync(host, ParseShell(rest), error, cancellationToken),
                "exec" => await ExecAsync(host, ParseExec(rest), error, cancellationToken),
                var other => throw new UsageException($"There is no command '{other}'."),
            };
        }
        catch (Exception failure) when (failure is UsageException or RpcException
            || (failure is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            return await ExplainAsync(failure, error, cancellationToken);
        }
    }

    private static async Task<int> ExplainAsync(Exception failure, TextWriter error, CancellationToken cancellationToken)
    {
        switch (failure)
        {
            case UsageException:
                await error.WriteLineAsync($"sbx: {failure.Message}");
                await error.WriteLineAsync(Usage);
                return UsageError;
            case RpcException refused when refused.StatusCode != StatusCode.Cancelled || !cancellationToken.IsCancellationRequested:
                await error.WriteLineAsync($"sbx: {refused.StatusCode}: {refused.Status.Detail}");
                return Failure;
            default:
                return Interrupted;
        }
    }

    private static async Task<int> CreateAsync(EnvironmentManagerClient client, TextWriter output, CancellationToken cancellationToken)
    {
        var sandbox = await client.CreateAsync(cancellationToken);
        await output.WriteLineAsync(sandbox.Id);
        return 0;
    }

    private static async Task<int> ListAsync(EnvironmentManagerClient client, TextWriter output, CancellationToken cancellationToken)
    {
        var sandboxes = await client.ListAsync(cancellationToken);
        await output.WriteLineAsync($"{"ID",-14}{"PHASE",-12}{"CREATED",-22}NODES");
        foreach (var sandbox in sandboxes)
        {
            var created = sandbox.CreatedAt?.ToDateTimeOffset().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) ?? "";
            await output.WriteLineAsync($"{sandbox.Id,-14}{PhaseName(sandbox.Phase),-12}{created,-22}{string.Join(',', sandbox.Nodes)}");
        }

        return 0;
    }

    private static async Task<int> WatchAsync(EnvironmentManagerClient client, string sandboxId, TextWriter output, CancellationToken cancellationToken)
    {
        await foreach (var status in client.WatchAsync(sandboxId, cancellationToken))
        {
            var at = status.At?.ToDateTimeOffset().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) ?? "";
            await output.WriteLineAsync($"{at}  {PhaseName(status.Phase),-11} {status.Message}");
        }

        await output.WriteLineAsync("destroyed");
        return 0;
    }

    private static async Task<int> TopologyAsync(
        Uri host,
        string sandboxId,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        using var factory = new SandboxSessionFactory();
        await using var session = await factory.OpenAsync(sandboxId, host.AbsoluteUri, cancellationToken);
        session.LinkChanged += (_, changed) => error.WriteLine($"sbx: the link is {changed.Link}");
        var printer = new TopologyPrinter(output);
        await foreach (var frame in session.State.WithCancellation(cancellationToken))
        {
            await printer.PrintAsync(frame);
        }

        await output.WriteLineAsync("the sandbox is gone");
        return 0;
    }

    private static async Task<int> ShellAsync(Uri host, (string SandboxId, Target Target) shell, TextWriter error, CancellationToken cancellationToken)
    {
        using var factory = new SandboxSessionFactory();
        await using var session = await factory.OpenAsync(shell.SandboxId, host.AbsoluteUri, cancellationToken);
        return await TerminalSession.RunAsync(session, shell.Target, error, cancellationToken);
    }

    private static async Task<int> DestroyAsync(EnvironmentManagerClient client, string sandboxId, TextWriter output, CancellationToken cancellationToken)
    {
        await client.DestroyAsync(sandboxId, cancellationToken);
        await output.WriteLineAsync($"destroyed {sandboxId}");
        return 0;
    }

    private static async Task<int> ExecAsync(Uri host, ExecOptions options, TextWriter error, CancellationToken cancellationToken)
    {
        var target = TargetOf(options.Node);
        using var factory = new SandboxSessionFactory();
        await using var session = await factory.OpenAsync(options.SandboxId, host.AbsoluteUri, cancellationToken);
        if (options.Every is not { } every)
        {
            return (await RunOnceAsync(session, target, options.Argv, error, cancellationToken)).Code;
        }

        session.LinkChanged += (_, changed) => error.WriteLine(changed.Link == SandboxLink.Live
            ? "sbx: the link is live"
            : $"sbx: the link is reconnecting, attempt {changed.ReconnectAttempt}");
        using var timer = new PeriodicTimer(every);
        do
        {
            await error.WriteLineAsync($"--- {DateTimeOffset.UtcNow.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}");
            if ((await RunOnceAsync(session, target, options.Argv, error, cancellationToken)).Error == ErrorCode.NotFound)
            {
                return Failure;
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));

        return Interrupted;
    }

    private static async Task<(int Code, ErrorCode? Error)> RunOnceAsync(
        ISandboxSession session,
        Target target,
        IReadOnlyList<string> argv,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var result = await session.ExecAsync(target, argv, Actor.Helper, cancellationToken);
        using (var stdout = Console.OpenStandardOutput())
        {
            await stdout.WriteAsync(result.Stdout.Memory, cancellationToken);
        }

        using (var stderr = Console.OpenStandardError())
        {
            await stderr.WriteAsync(result.Stderr.Memory, cancellationToken);
        }

        if (result.Exit.Error is { } failed)
        {
            await error.WriteLineAsync($"sbx: {failed.Code}: {failed.Message}");
            return (Failure, failed.Code);
        }

        return (result.Exit.ExitCode, null);
    }

    private static (Uri Host, IReadOnlyList<string> Remaining) ParseHost(IReadOnlyList<string> args)
    {
        var host = DefaultHost;
        var start = 0;
        if (args.Count > 0 && args[0] == "--host")
        {
            host = args.Count > 1 ? args[1] : throw new UsageException("--host needs a URL.");
            start = 2;
        }

        if (!Uri.TryCreate(host, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new UsageException($"--host must be an http:// or https:// URL, not '{host}'.");
        }

        return (uri, [.. args.Skip(start)]);
    }

    private static bool NoArguments(IReadOnlyList<string> args) =>
        args.Count == 1 ? true : throw new UsageException($"{args[0]} takes no arguments.");

    private static string SandboxIdOf(IReadOnlyList<string> args) =>
        args.Count == 2 ? args[1] : throw new UsageException($"{args[0]} takes one sandbox ID.");

    private static Target TargetOf(string? node) =>
        node is null ? new Target { Workstation = new Workstation() } : new Target { Node = node };

    private static (string SandboxId, Target Target) ParseShell(IReadOnlyList<string> args) => args switch
    {
        [_, var id] => (id, TargetOf(null)),
        [_, var id, "--node", var node] => (id, TargetOf(node)),
        _ => throw new UsageException("shell takes a sandbox ID and, for a node, --node <name>."),
    };

    private static ExecOptions ParseExec(IReadOnlyList<string> args)
    {
        if (args.Count < 2 || args[1].StartsWith('-'))
        {
            throw new UsageException("exec needs a sandbox ID, then the command.");
        }

        string? node = null;
        TimeSpan? every = null;
        var index = 2;
        while (index < args.Count && args[index].StartsWith("--", StringComparison.Ordinal))
        {
            var option = args[index];
            if (option == "--")
            {
                index++;
                break;
            }

            var value = index + 1 < args.Count ? args[index + 1] : throw new UsageException($"{option} needs a value.");
            switch (option)
            {
                case "--node":
                    node = value;
                    break;
                case "--every":
                    every = double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0.1
                        ? TimeSpan.FromSeconds(seconds)
                        : throw new UsageException("--every needs a number of seconds, at least 0.1.");
                    break;
                default:
                    throw new UsageException($"exec has no option {option}.");
            }

            index += 2;
        }

        if (index >= args.Count)
        {
            throw new UsageException("exec needs the command to run.");
        }

        return new ExecOptions(args[1], node, every, [.. args.Skip(index)]);
    }

    private static string PhaseName(SandboxPhase phase) => phase switch
    {
        SandboxPhase.Booting => "booting",
        SandboxPhase.Ready => "ready",
        SandboxPhase.InUse => "in-use",
        SandboxPhase.Failed => "failed",
        SandboxPhase.Destroying => "destroying",
        _ => "unknown",
    };
}

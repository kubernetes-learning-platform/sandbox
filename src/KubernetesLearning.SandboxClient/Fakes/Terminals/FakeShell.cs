using System.Globalization;

namespace KubernetesLearning.SandboxClient.Fakes.Terminals;

internal sealed class FakeShell(Func<IReadOnlyList<string>, string?> kubectl, string? node = null, Func<string>? fix = null)
{
    public const string Greeting = "This is a fake terminal. Type help to see what it answers.\n";

    private const string ClearScreen = "\e[H\e[2J\e[3J";

    private const string Kubectl = "  kubectl get pods|nodes|deployments|replicasets|services|ingresses\n";
    private const string Fix = "  fix, which solves the scenario's step\n";

    private readonly string host = node ?? "workstation";

    public string Prompt => $"learner@{host}:~$ ";

    private string Help =>
        $"This terminal is a fake. It answers only:\n{(node is null ? Kubectl : "")}{(fix is null ? "" : Fix)}  whoami, hostname, stty size, clear, help, exit\n";

    private string Goodbye => node is null ? "logout\n" : $"logout\nConnection to {node} closed.\n";

    public FakeShellResult Run(string line, uint cols, uint rows)
    {
        var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words switch
        {
            [] => new FakeShellResult(""),
            ["help"] => new FakeShellResult(Help),
            ["kubectl", .. var args] when node is null => new FakeShellResult(kubectl(args) ?? NotRun(line)),
            ["fix"] when fix is not null => new FakeShellResult(fix()),
            ["whoami"] => new FakeShellResult("learner\n"),
            ["hostname"] => new FakeShellResult($"{host}\n"),
            ["stty", "size"] => new FakeShellResult(string.Create(CultureInfo.InvariantCulture, $"{rows} {cols}\n")),
            ["clear"] => new FakeShellResult(ClearScreen),
            ["exit" or "logout"] => LogOut(0),
            ["exit", var code] when byte.TryParse(code, CultureInfo.InvariantCulture, out var exitCode) => LogOut(exitCode),
            _ => new FakeShellResult(NotRun(line)),
        };
    }

    public FakeShellResult LogOut(int exitCode) => new(Goodbye, exitCode);

    private static string NotRun(string line) =>
        $"fake: \"{line.Trim()}\" didn't run, because this terminal is a fake. Type help to see what it answers.\n";
}

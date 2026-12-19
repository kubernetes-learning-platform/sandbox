using System.Globalization;

namespace KubernetesLearning.SandboxClient.Fakes.Terminals;

internal sealed class FakeShell(Func<IReadOnlyList<string>, string?> kubectl)
{
    public const string Prompt = "learner@workstation:~$ ";
    public const string Greeting = "This is a fake terminal. Type help to see what it answers.\n";

    private const string ClearScreen = "\e[H\e[2J\e[3J";

    private const string Help = """
        This terminal is a fake. It answers only:
          kubectl get pods|nodes|deployments|replicasets|services
          whoami, hostname, stty size, clear, help, exit

        """;

    public FakeShellResult Run(string line, uint cols, uint rows)
    {
        var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words switch
        {
            [] => new FakeShellResult(""),
            ["help"] => new FakeShellResult(Help),
            ["kubectl", .. var args] => new FakeShellResult(kubectl(args) ?? NotRun(line)),
            ["whoami"] => new FakeShellResult("learner\n"),
            ["hostname"] => new FakeShellResult("workstation\n"),
            ["stty", "size"] => new FakeShellResult(string.Create(CultureInfo.InvariantCulture, $"{rows} {cols}\n")),
            ["clear"] => new FakeShellResult(ClearScreen),
            ["exit" or "logout"] => new FakeShellResult("logout\n", 0),
            ["exit", var code] when byte.TryParse(code, CultureInfo.InvariantCulture, out var exitCode) => new FakeShellResult("logout\n", exitCode),
            _ => new FakeShellResult(NotRun(line)),
        };
    }

    private static string NotRun(string line) =>
        $"fake: \"{line.Trim()}\" didn't run, because this terminal is a fake. Type help to see what it answers.\n";
}

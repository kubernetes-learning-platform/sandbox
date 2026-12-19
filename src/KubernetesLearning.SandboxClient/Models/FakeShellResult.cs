namespace KubernetesLearning.SandboxClient.Fakes.Terminals;

internal sealed record FakeShellResult(string Output, int? ExitCode = null);

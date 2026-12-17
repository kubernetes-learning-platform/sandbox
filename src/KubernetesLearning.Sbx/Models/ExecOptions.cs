namespace KubernetesLearning.Sbx.Cli;

public sealed record ExecOptions(string SandboxId, string? Node, TimeSpan? Every, IReadOnlyList<string> Argv);

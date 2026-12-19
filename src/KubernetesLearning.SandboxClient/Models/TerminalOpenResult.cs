using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

public sealed record TerminalOpenResult(ISandboxTerminal? Terminal, Error? Error);

using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Real;

internal sealed record SandboxReply(HarnessFrame? Frame, Error? Error);

using Google.Protobuf;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

/// <summary>A finished command: everything it wrote, and how it ended.</summary>
/// <param name="Stdout">Its standard output.</param>
/// <param name="Stderr">Its standard error.</param>
/// <param name="Exit">Its exit code and duration, or the error that kept it from running to the end.</param>
public sealed record ExecResult(ByteString Stdout, ByteString Stderr, ExecExit Exit);

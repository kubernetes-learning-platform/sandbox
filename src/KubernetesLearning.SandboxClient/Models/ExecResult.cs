using Google.Protobuf;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

public sealed record ExecResult(ByteString Stdout, ByteString Stderr, ExecExit Exit);

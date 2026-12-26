using Google.Protobuf;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

public interface ISandboxTerminal
{
    IAsyncEnumerable<ByteString> Output { get; }

    int? ExitCode { get; }

    Task<Error?> WriteAsync(ByteString data, CancellationToken cancellationToken = default);

    Task<Error?> ResizeAsync(uint cols, uint rows, CancellationToken cancellationToken = default);

    Task<Error?> CloseAsync(CancellationToken cancellationToken = default);
}

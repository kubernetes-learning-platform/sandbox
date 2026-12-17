using System.Runtime.CompilerServices;
using Grpc.Core;
using Grpc.Net.Client;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Real;

public sealed class EnvironmentManagerClient : IDisposable
{
    public const string SandboxIdHeader = "sandbox-id";

    private static readonly TimeSpan keepAlive = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan connectTimeout = TimeSpan.FromSeconds(10);

    private readonly GrpcChannel channel;
    private readonly EnvironmentManagerService.EnvironmentManagerServiceClient client;

    public EnvironmentManagerClient(Uri host)
    {
        ArgumentNullException.ThrowIfNull(host);
        Host = host;
        channel = GrpcChannel.ForAddress(host, new GrpcChannelOptions
        {
            HttpHandler = new SocketsHttpHandler
            {
                ConnectTimeout = connectTimeout,
                KeepAlivePingDelay = keepAlive,
                KeepAlivePingTimeout = keepAlive,
                PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
                EnableMultipleHttp2Connections = true,
            },
            DisposeHttpClient = true,
        });
        client = new EnvironmentManagerService.EnvironmentManagerServiceClient(channel);
    }

    public Uri Host { get; }

    public async Task<Sandbox> CreateAsync(CancellationToken cancellationToken = default) =>
        (await client.CreateSandboxAsync(new CreateSandboxRequest(), cancellationToken: cancellationToken).ConfigureAwait(false)).Sandbox;

    public async Task DestroyAsync(string sandboxId, CancellationToken cancellationToken = default) =>
        await client.DestroySandboxAsync(new DestroySandboxRequest { SandboxId = sandboxId }, cancellationToken: cancellationToken).ConfigureAwait(false);

    public async Task<Sandbox> GetAsync(string sandboxId, CancellationToken cancellationToken = default) =>
        (await client.GetSandboxAsync(new GetSandboxRequest { SandboxId = sandboxId }, cancellationToken: cancellationToken).ConfigureAwait(false)).Sandbox;

    public async Task<IReadOnlyList<Sandbox>> ListAsync(CancellationToken cancellationToken = default) =>
        (await client.ListSandboxesAsync(new ListSandboxesRequest(), cancellationToken: cancellationToken).ConfigureAwait(false)).Sandboxes;

    public async IAsyncEnumerable<SandboxStatus> WatchAsync(
        string sandboxId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var call = client.WatchSandbox(new WatchSandboxRequest { SandboxId = sandboxId }, cancellationToken: cancellationToken);
        await foreach (var response in call.ResponseStream.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return response.Status;
        }
    }

    public AsyncDuplexStreamingCall<ConnectRequest, ConnectResponse> Connect(string sandboxId, CancellationToken cancellationToken = default) =>
        client.Connect(new Metadata { { SandboxIdHeader, sandboxId } }, cancellationToken: cancellationToken);

    public void Dispose() => channel.Dispose();
}

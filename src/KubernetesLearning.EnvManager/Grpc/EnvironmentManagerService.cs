using Grpc.Core;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.EnvManager.Providers;
using KubernetesLearning.EnvManager.Relay;
using KubernetesLearning.V1;
using EnvironmentManagerServiceBase = KubernetesLearning.V1.EnvironmentManagerService.EnvironmentManagerServiceBase;

namespace KubernetesLearning.EnvManager.Grpc;

public sealed class EnvironmentManagerService(
    SandboxRegistry registry,
    HarnessRelay relay,
    IHostApplicationLifetime lifetime) : EnvironmentManagerServiceBase
{
    public const string SandboxIdHeader = "sandbox-id";

    public override async Task<CreateSandboxResponse> CreateSandbox(CreateSandboxRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var entry = await registry.CreateAsync(context.CancellationToken);
            return new CreateSandboxResponse { Sandbox = entry.Describe(registry.Host) };
        }
        catch (SandboxLimitException exception)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, exception.Message));
        }
        catch (ProviderException exception)
        {
            throw new RpcException(new Status(StatusCode.Internal, exception.Message));
        }
    }

    public override async Task<DestroySandboxResponse> DestroySandbox(DestroySandboxRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var sandboxId = ValidId(request.SandboxId);
        try
        {
            if (!await registry.DestroyAsync(sandboxId, context.CancellationToken))
            {
                throw NotFound(sandboxId);
            }
        }
        catch (ProviderException exception)
        {
            throw new RpcException(new Status(StatusCode.Internal, exception.Message));
        }

        return new DestroySandboxResponse();
    }

    public override Task<GetSandboxResponse> GetSandbox(GetSandboxRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = Existing(request.SandboxId);
        return Task.FromResult(new GetSandboxResponse { Sandbox = entry.Describe(registry.Host) });
    }

    public override Task<ListSandboxesResponse> ListSandboxes(ListSandboxesRequest request, ServerCallContext context)
    {
        var response = new ListSandboxesResponse();
        response.Sandboxes.AddRange(registry.List().Select(entry => entry.Describe(registry.Host)));
        return Task.FromResult(response);
    }

    public override async Task WatchSandbox(
        WatchSandboxRequest request,
        IServerStreamWriter<WatchSandboxResponse> responseStream,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(context);
        var entry = Existing(request.SandboxId);
        using var watch = entry.Watch();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, lifetime.ApplicationStopping);
        try
        {
            await foreach (var status in watch.Statuses.ReadAllAsync(stop.Token))
            {
                await responseStream.WriteAsync(new WatchSandboxResponse { Status = status }, stop.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "envmgr is shutting down."));
        }
    }

    public override async Task Connect(
        IAsyncStreamReader<ConnectRequest> requestStream,
        IServerStreamWriter<ConnectResponse> responseStream,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sandboxId = context.RequestHeaders.GetValue(SandboxIdHeader);
        if (!SandboxIds.IsValid(sandboxId))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"Name the sandbox in the {SandboxIdHeader} header, as {SandboxIds.Length} lowercase hex characters."));
        }

        var entry = registry.Find(sandboxId) ?? throw NotFound(sandboxId);
        await relay.RunApiAsync(
            entry,
            requestStream,
            responseStream,
            () => context.WriteResponseHeadersAsync(new Metadata()),
            context.CancellationToken);
    }

    private SandboxEntry Existing(string sandboxId)
    {
        var id = ValidId(sandboxId);
        return registry.Find(id) ?? throw NotFound(id);
    }

    private static string ValidId(string sandboxId) =>
        SandboxIds.IsValid(sandboxId)
            ? sandboxId
            : throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"sandbox_id must be {SandboxIds.Length} lowercase hex characters."));

    private static RpcException NotFound(string sandboxId) =>
        new(new Status(StatusCode.NotFound, $"There is no sandbox {sandboxId}."));
}

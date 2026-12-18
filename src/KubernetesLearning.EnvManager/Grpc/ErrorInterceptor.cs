using Grpc.Core;
using Grpc.Core.Interceptors;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.EnvManager.Providers;

namespace KubernetesLearning.EnvManager.Grpc;

public sealed class ErrorInterceptor(IHostApplicationLifetime lifetime) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        TResponse? response = null;
        await MapErrorsAsync(async () => response = await continuation(request, context));
        return response!;
    }

    public override Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        return MapErrorsAsync(() => continuation(request, responseStream, context));
    }

    public override Task DuplexStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        DuplexStreamingServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        return MapErrorsAsync(() => continuation(requestStream, responseStream, context));
    }

    private async Task MapErrorsAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Exception exception) when (StatusOf(exception) is { } status)
        {
            throw new RpcException(status);
        }
    }

    private Status? StatusOf(Exception exception) => exception switch
    {
        SandboxLimitException => new Status(StatusCode.ResourceExhausted, exception.Message),
        ProviderException => new Status(StatusCode.Internal, exception.Message),
        OperationCanceledException when lifetime.ApplicationStopping.IsCancellationRequested =>
            new Status(StatusCode.Unavailable, "envmgr is shutting down."),
        _ => null,
    };
}

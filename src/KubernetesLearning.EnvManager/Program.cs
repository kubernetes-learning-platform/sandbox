using KubernetesLearning.EnvManager;
using KubernetesLearning.EnvManager.Grpc;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.EnvManager.Providers;
using KubernetesLearning.EnvManager.Providers.Process;
using KubernetesLearning.EnvManager.Providers.Sysbox;
using KubernetesLearning.EnvManager.Queue;
using KubernetesLearning.EnvManager.Relay;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

try
{
    var settings = EnvManagerSettings.Load(builder.Configuration);

    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.Listen(settings.GrpcListen, listen => listen.Protocols = HttpProtocols.Http2);
        kestrel.Listen(settings.HarnessListen, listen => listen.Protocols = HttpProtocols.Http1);
    });
    builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
    builder.Services.AddGrpc(grpc => grpc.Interceptors.Add<ErrorInterceptor>());
    builder.Services.AddSingleton(settings);
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<StateStore>();
    if (settings.Provider == SandboxProviderKind.Sysbox)
    {
        builder.Services.AddSingleton<IDocker, DockerCli>();
        builder.Services.AddSingleton<ISandboxProvider, SysboxProvider>();
    }
    else
    {
        builder.Services.AddSingleton<ISandboxProvider, ProcessProvider>();
    }

    builder.Services.AddSingleton<SandboxRegistry>();
    builder.Services.AddSingleton<HarnessRelay>();
    builder.Services.AddSingleton<HarnessWebSocketEndpoint>();
    builder.Services.AddHostedService<SandboxSweep>();
    builder.Services.AddHostedService<WorkQueueWorker>();

    var app = builder.Build();
    await app.Services.GetRequiredService<SandboxRegistry>().StartAsync(app.Lifetime.ApplicationStopping);

    var harnessEndpoint = app.Services.GetRequiredService<HarnessWebSocketEndpoint>();
    app.MapWhen(
        context => context.Connection.LocalPort == settings.HarnessListen.Port,
        harness => harness
            .UseWebSockets(new WebSocketOptions
            {
                KeepAliveInterval = HarnessWebSocketEndpoint.KeepAlive,
                KeepAliveTimeout = HarnessWebSocketEndpoint.KeepAlive,
            })
            .Run(harnessEndpoint.HandleAsync));
    app.MapGrpcService<EnvironmentManagerService>();

    await app.RunAsync();
    return 0;
}
catch (Exception failure) when (failure is EnvManagerSettingsException or ProviderException)
{
    await Console.Error.WriteLineAsync(failure.Message);
    return failure is EnvManagerSettingsException ? 2 : 1;
}

using KubernetesLearning.EnvManager;
using KubernetesLearning.EnvManager.Grpc;
using KubernetesLearning.EnvManager.Lifecycle;
using KubernetesLearning.EnvManager.Providers;
using KubernetesLearning.EnvManager.Providers.Process;
using KubernetesLearning.EnvManager.Relay;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

EnvManagerSettings settings;
try
{
    settings = EnvManagerSettings.Load(builder.Configuration);
}
catch (EnvManagerSettingsException exception)
{
    await Console.Error.WriteLineAsync(exception.Message);
    return 2;
}

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Listen(settings.GrpcListen, listen => listen.Protocols = HttpProtocols.Http2);
    kestrel.Listen(settings.HarnessListen, listen => listen.Protocols = HttpProtocols.Http1);
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.AddGrpc();
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<StateStore>();
builder.Services.AddSingleton<ISandboxProvider, ProcessProvider>();
builder.Services.AddSingleton<SandboxRegistry>();
builder.Services.AddSingleton<HarnessRelay>();
builder.Services.AddSingleton<HarnessWebSocketEndpoint>();

var app = builder.Build();
try
{
    await app.Services.GetRequiredService<SandboxRegistry>().StartAsync(app.Lifetime.ApplicationStopping);
}
catch (EnvManagerSettingsException exception)
{
    await Console.Error.WriteLineAsync(exception.Message);
    return 2;
}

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

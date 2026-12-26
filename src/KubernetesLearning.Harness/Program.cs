using System.Runtime.InteropServices;
using KubernetesLearning.Harness;
using KubernetesLearning.Harness.Cluster;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Handlers;
using KubernetesLearning.Harness.Hosting;
using KubernetesLearning.Harness.Topology;
using KubernetesLearning.Harness.Transport;

using var stopping = new CancellationTokenSource();

void Stop(PosixSignalContext context)
{
    context.Cancel = true;
    stopping.Cancel();
}

using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

HarnessSettings settings;
try
{
    settings = HarnessSettings.Load(Environment.GetEnvironmentVariable, HarnessSettings.DefaultEnvFile);
}
catch (HarnessSettingsException exception)
{
    Log.Error(exception.Message);
    return 2;
}

Log.Info($"harness {HarnessVersion.Current} for sandbox {settings.SandboxId}");
var readyFile = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ClusterBootstrap.ReadyFileName);
var bootstrap = new ClusterBootstrap(settings.Nodes, readyFile, TimeProvider.System);
var state = new StatePublisher(bootstrap, TimeProvider.System);
using var terminals = new PtyHandler(settings.Nodes, TimeProvider.System);
var host = new HarnessHost(
    new WebSocketTransport(settings, TimeProvider.System),
    new FrameRouter(new ExecHandler(settings.Nodes, TimeProvider.System), terminals, state),
    bootstrap,
    terminals,
    state);
await host.RunAsync(stopping.Token);
Log.Info("harness stopped");
return 0;

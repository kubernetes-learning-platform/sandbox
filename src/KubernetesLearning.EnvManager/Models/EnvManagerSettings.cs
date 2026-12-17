using System.Globalization;
using System.Net;
using KubernetesLearning.EnvManager.Providers;

namespace KubernetesLearning.EnvManager;

public sealed record EnvManagerSettings(
    SandboxProviderKind Provider,
    IPEndPoint GrpcListen,
    IPEndPoint HarnessListen,
    int MaxConcurrent,
    string StateDir,
    string? ProcessHarnessPath)
{
    public const string ProviderKey = "Provider";
    public const string GrpcListenKey = "Grpc:Listen";
    public const string HarnessListenKey = "Harness:Listen";
    public const string MaxConcurrentKey = "Sandbox:MaxConcurrent";
    public const string StateDirKey = "StateDir";
    public const string ProcessHarnessPathKey = "Process:HarnessPath";

    public const string DefaultGrpcListen = "127.0.0.1:7070";
    public const string DefaultHarnessListen = "127.0.0.1:7071";
    public const int DefaultMaxConcurrent = 1;
    public const string DefaultStateDir = "/var/lib/kubernetes-learning";

    public static EnvManagerSettings Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string? Get(string key) =>
            configuration[key] is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        var provider = Get(ProviderKey) switch
        {
            "Process" => SandboxProviderKind.Process,
            "Sysbox" or "Qemu" => throw new EnvManagerSettingsException(
                $"Provider={Get(ProviderKey)} isn't built yet. Use Provider=Process."),
            null => throw new EnvManagerSettingsException("Set Provider. Process is the only provider so far."),
            var other => throw new EnvManagerSettingsException($"Provider must be Process, Sysbox or Qemu, not '{other}'."),
        };

        var grpcListen = Endpoint(GrpcListenKey, Get(GrpcListenKey) ?? DefaultGrpcListen);
        var harnessListen = Endpoint(HarnessListenKey, Get(HarnessListenKey) ?? DefaultHarnessListen);
        if (grpcListen.Port == harnessListen.Port)
        {
            throw new EnvManagerSettingsException(
                $"{Variable(GrpcListenKey)} and {Variable(HarnessListenKey)} need different ports.");
        }

        var maxConcurrent = DefaultMaxConcurrent;
        if (Get(MaxConcurrentKey) is { } maxText
            && (!int.TryParse(maxText, NumberStyles.None, CultureInfo.InvariantCulture, out maxConcurrent) || maxConcurrent < 1))
        {
            throw new EnvManagerSettingsException($"{Variable(MaxConcurrentKey)} must be a whole number of at least 1.");
        }

        var stateDir = Path.GetFullPath(Get(StateDirKey) ?? DefaultStateDir);

        string? harnessPath = null;
        if (provider == SandboxProviderKind.Process)
        {
            harnessPath = Get(ProcessHarnessPathKey) is { } path
                ? Path.GetFullPath(path)
                : throw new EnvManagerSettingsException(
                    $"Set {Variable(ProcessHarnessPathKey)} to the harness executable for Provider=Process.");
            if (!File.Exists(harnessPath))
            {
                throw new EnvManagerSettingsException($"{Variable(ProcessHarnessPathKey)}: there is no file at {harnessPath}.");
            }
        }

        return new EnvManagerSettings(provider, grpcListen, harnessListen, maxConcurrent, stateDir, harnessPath);
    }

    private static IPEndPoint Endpoint(string key, string value) =>
        IPEndPoint.TryParse(value, out var endpoint) && endpoint.Port != 0
            ? endpoint
            : throw new EnvManagerSettingsException(
                $"{Variable(key)} must be an IP address and a port, such as 127.0.0.1:7070, not '{value}'.");

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}

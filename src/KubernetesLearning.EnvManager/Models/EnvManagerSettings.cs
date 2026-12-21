using System.Globalization;
using System.Net;
using KubernetesLearning.EnvManager.Diagnostics;
using KubernetesLearning.EnvManager.Providers;

namespace KubernetesLearning.EnvManager;

public sealed record EnvManagerSettings(
    SandboxProviderKind Provider,
    IPEndPoint GrpcListen,
    IPEndPoint HarnessListen,
    int MaxConcurrent,
    TimeSpan MaxLifetime,
    Uri? RabbitMqUrl,
    string StateDir,
    string? ProcessHarnessPath,
    string? SysboxNodeImage,
    string? SysboxWorkstationImage)
{
    public const string ProviderKey = "Provider";
    public const string GrpcListenKey = "Grpc:Listen";
    public const string HarnessListenKey = "Harness:Listen";
    public const string MaxConcurrentKey = "Sandbox:MaxConcurrent";
    public const string MaxLifetimeKey = "Sandbox:MaxLifetime";
    public const string RabbitMqUrlKey = "RabbitMq:Url";
    public const string StateDirKey = "StateDir";
    public const string ProcessHarnessPathKey = "Process:HarnessPath";
    public const string SysboxNodeImageKey = "Sysbox:NodeImage";
    public const string SysboxWorkstationImageKey = "Sysbox:WorkstationImage";

    public const string DefaultGrpcListen = "127.0.0.1:7070";
    public const string DefaultHarnessListen = "127.0.0.1:7071";
    public const int DefaultMaxConcurrent = 1;
    public static readonly TimeSpan DefaultMaxLifetime = TimeSpan.FromHours(4);
    public const string DefaultStateDir = "/var/lib/kubernetes-learning";
    public const string ImageRegistry = "ghcr.io/kubernetes-learning-platform";

    public static EnvManagerSettings Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string? Get(string key) =>
            configuration[key] is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        var provider = Get(ProviderKey) switch
        {
            "Process" => SandboxProviderKind.Process,
            "Sysbox" => SandboxProviderKind.Sysbox,
            "Qemu" => throw new EnvManagerSettingsException("Provider=Qemu isn't built yet. Use Sysbox or Process."),
            null => throw new EnvManagerSettingsException("Set Provider to Sysbox or Process."),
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

        var maxLifetime = DefaultMaxLifetime;
        if (Get(MaxLifetimeKey) is { } lifetimeText
            && (!TimeSpan.TryParseExact(lifetimeText, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out maxLifetime)
                || maxLifetime <= TimeSpan.Zero))
        {
            throw new EnvManagerSettingsException(
                $"{Variable(MaxLifetimeKey)} must be hours, minutes and seconds, such as 04:00:00, and less than a day.");
        }

        var rabbitMqUrl = Get(RabbitMqUrlKey) is { } url ? QueueUrl(url) : null;
        if (rabbitMqUrl is not null
            && (grpcListen.Address.Equals(IPAddress.Any) || grpcListen.Address.Equals(IPAddress.IPv6Any)))
        {
            throw new EnvManagerSettingsException(
                $"With {Variable(RabbitMqUrlKey)}, {Variable(GrpcListenKey)} must be one address that api can reach, not {grpcListen}, because envmgr sends it to api.");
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

        string? nodeImage = null;
        string? workstationImage = null;
        if (provider == SandboxProviderKind.Sysbox)
        {
            if (IPAddress.IsLoopback(harnessListen.Address)
                || harnessListen.Address.Equals(IPAddress.Any)
                || harnessListen.Address.Equals(IPAddress.IPv6Any))
            {
                throw new EnvManagerSettingsException(
                    $"Provider=Sysbox needs {Variable(HarnessListenKey)} on one address that sandboxes can reach, such as Docker's bridge address, not {harnessListen}.");
            }

            nodeImage = Get(SysboxNodeImageKey) ?? $"{ImageRegistry}/sandbox-node:v{EnvManagerVersion.Current}";
            workstationImage = Get(SysboxWorkstationImageKey) ?? $"{ImageRegistry}/sandbox-workstation:v{EnvManagerVersion.Current}";
        }

        return new EnvManagerSettings(
            provider,
            grpcListen,
            harnessListen,
            maxConcurrent,
            maxLifetime,
            rabbitMqUrl,
            stateDir,
            harnessPath,
            nodeImage,
            workstationImage);
    }

    private static IPEndPoint Endpoint(string key, string value) =>
        IPEndPoint.TryParse(value, out var endpoint) && endpoint.Port != 0
            ? endpoint
            : throw new EnvManagerSettingsException(
                $"{Variable(key)} must be an IP address and a port, such as 127.0.0.1:7070, not '{value}'.");

    private static Uri QueueUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "amqp" or "amqps"
            ? url
            : throw new EnvManagerSettingsException($"{Variable(RabbitMqUrlKey)} must be an amqp:// or amqps:// address.");

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}

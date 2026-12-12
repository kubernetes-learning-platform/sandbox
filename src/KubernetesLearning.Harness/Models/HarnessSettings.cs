namespace KubernetesLearning.Harness;

public sealed record HarnessSettings(Uri Url, string SandboxId, string Token)
{
    public const string DefaultEnvFile = "/etc/kubernetes-learning/harness.env";
    public const string KeyPrefix = "Harness__";
    public const string UrlKey = "Harness__Url";
    public const string SandboxIdKey = "Harness__SandboxId";
    public const string TokenKey = "Harness__Token";

    public static HarnessSettings Load(Func<string, string?> getEnvironmentVariable, string envFilePath)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentException.ThrowIfNullOrWhiteSpace(envFilePath);

        var file = ReadEnvFile(envFilePath);
        string? Get(string key) =>
            getEnvironmentVariable(key) is { } value && !string.IsNullOrWhiteSpace(value)
                ? value.Trim()
                : file.GetValueOrDefault(key);

        var url = Get(UrlKey);
        var sandboxId = Get(SandboxIdKey);
        var token = Get(TokenKey);

        string[] missing = [.. new[] { (UrlKey, url), (SandboxIdKey, sandboxId), (TokenKey, token) }
            .Where(setting => string.IsNullOrWhiteSpace(setting.Item2))
            .Select(setting => setting.Item1)];
        if (missing.Length > 0)
        {
            throw new HarnessSettingsException(
                $"Set {string.Join(", ", missing)} in the environment or in {envFilePath}.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("ws" or "wss"))
        {
            throw new HarnessSettingsException($"{UrlKey} must be a ws:// or wss:// URL.");
        }

        return new HarnessSettings(uri, sandboxId!, token!);
    }

    public override string ToString() => $"HarnessSettings {{ Url = {Url}, SandboxId = {SandboxId} }}";

    private static Dictionary<string, string> ReadEnvFile(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return values;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new HarnessSettingsException($"Couldn't read {path}: {exception.Message}");
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (line.Length == 0 || line[0] == '#' || equals <= 0)
            {
                continue;
            }

            var value = Unquote(line[(equals + 1)..].Trim());
            if (value.Length > 0)
            {
                values[line[..equals].Trim()] = value;
            }
        }

        return values;
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0] ? value[1..^1] : value;
}

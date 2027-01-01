using System.Text.RegularExpressions;

namespace KubernetesLearning.SandboxClient.Fakes;

internal static partial class FakeApply
{
    public static IReadOnlyList<string>? Run(FakeCluster cluster, string yaml)
    {
        var lines = new List<string>();
        foreach (var document in Separator().Split(yaml.ReplaceLineEndings("\n")).Where(document => Content().IsMatch(document)))
        {
            if ((ApiVersion().Match(document), Kind().Match(document), Name().Match(document)) is not
                ({ Success: true } apiVersion, { Success: true } kind, { Success: true } name))
            {
                return null;
            }

            var type = kind.Groups[1].Value;
            var group = apiVersion.Groups[1].Value.Split('/') is [var prefix, _] ? $".{prefix}" : "";
            var exists = cluster.OfKind(type).Any(entity => entity.Name == name.Groups["name"].Value);
            lines.Add($"{type.ToLowerInvariant()}{group}/{name.Groups["name"].Value} {(exists ? "configured" : "created")}");
        }

        return lines.Count > 0 ? lines : null;
    }

    [GeneratedRegex("^---.*$", RegexOptions.Multiline)]
    private static partial Regex Separator();

    [GeneratedRegex(@"^\s*[^\s#]", RegexOptions.Multiline)]
    private static partial Regex Content();

    [GeneratedRegex("""^apiVersion:\s*["']?([\w./]+)""", RegexOptions.Multiline)]
    private static partial Regex ApiVersion();

    [GeneratedRegex("""^kind:\s*["']?(\w+)""", RegexOptions.Multiline)]
    private static partial Regex Kind();

    [GeneratedRegex("""^metadata:[ \t]*(?:\{[^}]*?\bname:\s*["']?(?<name>[\w.-]+)|\n(?:[ \t]+.*\n)*?[ \t]+name:\s*["']?(?<name>[\w.-]+))""", RegexOptions.Multiline)]
    private static partial Regex Name();
}

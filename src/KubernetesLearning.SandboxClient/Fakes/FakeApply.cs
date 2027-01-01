using System.Text.RegularExpressions;

namespace KubernetesLearning.SandboxClient.Fakes;

internal static partial class FakeApply
{
    private const string DefaultNamespace = "default";

    public static IReadOnlyList<string>? Run(FakeCluster cluster, string yaml)
    {
        var lines = new List<string>();
        foreach (var document in Separator().Split(yaml.ReplaceLineEndings("\n")).Where(document => Content().IsMatch(document)))
        {
            var metadata = Metadata().Match(document).Value;
            if ((ApiVersion().Match(document), Kind().Match(document), Name().Match(metadata)) is not
                ({ Success: true } apiVersion, { Success: true } kind, { Success: true } name))
            {
                return null;
            }

            var type = kind.Groups[1].Value;
            var group = apiVersion.Groups[1].Value.Split('/') is [var prefix, _] ? $".{prefix}" : "";
            var place = Namespace().Match(metadata) is { Success: true } written ? written.Groups[1].Value : DefaultNamespace;
            var exists = cluster.OfKind(type).Any(entity =>
                entity.Name == name.Groups[1].Value && (entity.Namespace.Length == 0 || entity.Namespace == place));
            lines.Add($"{type.ToLowerInvariant()}{group}/{name.Groups[1].Value} {(exists ? "configured" : "created")}");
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

    [GeneratedRegex(@"^metadata:[ \t]*(?:\{[^}]*\}|\n(?:[ \t]+.*(?:\n|\z))+)", RegexOptions.Multiline)]
    private static partial Regex Metadata();

    [GeneratedRegex("""(?:^[ \t]+|[{,]\s*)name:\s*["']?([\w.-]+)""", RegexOptions.Multiline)]
    private static partial Regex Name();

    [GeneratedRegex("""(?:^[ \t]+|[{,]\s*)namespace:\s*["']?([\w.-]+)""", RegexOptions.Multiline)]
    private static partial Regex Namespace();
}

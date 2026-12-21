using System.Globalization;
using KubernetesLearning.V1;

namespace KubernetesLearning.Sbx.Cli;

public sealed class TopologyPrinter(TextWriter output)
{
    private readonly Dictionary<string, string> names = new(StringComparer.Ordinal);

    public async Task PrintAsync(HarnessFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        switch (frame.BodyCase)
        {
            case HarnessFrame.BodyOneofCase.ClusterStatus:
                await output.WriteLineAsync($"cluster {frame.ClusterStatus.Phase}: {frame.ClusterStatus.Message}");
                break;
            case HarnessFrame.BodyOneofCase.Snapshot:
                var snapshot = frame.Snapshot;
                names.Clear();
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"snapshot, revision {snapshot.Revision}: {snapshot.Entities.Count} entities, {snapshot.Edges.Count} edges"));
                await PrintAsync(snapshot.Entities, snapshot.Edges);
                break;
            case HarnessFrame.BodyOneofCase.Diff:
                var diff = frame.Diff;
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture, $"diff, revision {diff.FromRevision} to {diff.ToRevision}"));
                await PrintAsync(diff.UpsertedEntities, diff.UpsertedEdges);
                foreach (var id in diff.RemovedEdgeIds)
                {
                    await output.WriteLineAsync($"  - {EdgeName(id)}");
                }

                foreach (var id in diff.RemovedEntityIds)
                {
                    await output.WriteLineAsync($"  - {NameOf(id)}");
                    names.Remove(id);
                }

                break;
            case HarnessFrame.BodyOneofCase.ClusterEvent:
                var seen = frame.ClusterEvent;
                await output.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"event {(seen.Warning ? "Warning" : "Normal")} {seen.Reason} x{seen.Count} {NameOf(seen.InvolvedId)}: {seen.Message}"));
                break;
            default:
                break;
        }
    }

    private async Task PrintAsync(IReadOnlyCollection<Entity> entities, IEnumerable<Edge> edges)
    {
        foreach (var entity in entities)
        {
            names[entity.Id] = entity.Namespace.Length == 0
                ? $"{entity.Kind}/{entity.Name}"
                : $"{entity.Kind}/{entity.Namespace}/{entity.Name}";
        }

        foreach (var entity in entities)
        {
            var status = entity.Status;
            var facts = string.Join(", ", entity.Facts.Select(fact => $"{fact.Key}={fact.Value}"));
            await output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"  + {NameOf(entity.Id)} {status.Health} {status.Phase} {status.Reason} {status.Ready}/{status.Desired} restarts {status.Restarts} [{facts}]"));
        }

        foreach (var edge in edges)
        {
            await output.WriteLineAsync($"  + {EdgeName(edge.Id)} {edge.State}");
        }
    }

    private string EdgeName(string id) =>
        id.Split(':') is [var type, var from, var to] ? $"{NameOf(from)} {type} {NameOf(to)}" : id;

    private string NameOf(string id) => names.GetValueOrDefault(id, id.Length == 0 ? "-" : id);
}

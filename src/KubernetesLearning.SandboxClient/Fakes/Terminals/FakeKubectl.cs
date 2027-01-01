using System.Globalization;
using System.Text;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Terminals;

internal static class FakeKubectl
{
    private const int ColumnGap = 3;

    public static string? Run(FakeCluster cluster, IReadOnlyList<string> args, DateTimeOffset now) => args switch
    {
        ["get", "pods" or "pod" or "po"] => Table(
            ["NAME", "READY", "STATUS", "RESTARTS", "AGE"],
            cluster.OfKind("Pod").Select(pod => new[]
            {
                pod.Name,
                $"{pod.Status.Ready}/{pod.Status.Desired}",
                pod.Status.Reason.Length > 0 ? pod.Status.Reason : pod.Status.Phase,
                Number(pod.Status.Restarts),
                Age(cluster, pod, now),
            })),
        ["get", "nodes" or "node" or "no"] => Table(
            ["NAME", "STATUS", "ROLES", "AGE", "VERSION"],
            cluster.OfKind("Node").Select(node => new[]
            {
                node.Name,
                node.Status.Phase,
                FactOf(node, "Role") == "control-plane" ? "control-plane" : "<none>",
                Age(cluster, node, now),
                FactOf(node, "Kubelet"),
            })),
        ["get", "deployments" or "deployment" or "deploy"] => Table(
            ["NAME", "READY", "UP-TO-DATE", "AVAILABLE", "AGE"],
            cluster.OfKind("Deployment").Select(deployment => new[]
            {
                deployment.Name,
                $"{deployment.Status.Ready}/{deployment.Status.Desired}",
                Number(LivePods(cluster, pod => FactOf(pod, "Image") == FactOf(deployment, "Image"))),
                Number(deployment.Status.Ready),
                Age(cluster, deployment, now),
            })),
        ["get", "replicasets" or "replicaset" or "rs"] => Table(
            ["NAME", "DESIRED", "CURRENT", "READY", "AGE"],
            cluster.OfKind("ReplicaSet").Select(replicaSet => new[]
            {
                replicaSet.Name,
                Number(replicaSet.Status.Desired),
                Number(LivePods(cluster, pod => replicaSet.Selector.All(label => pod.Labels.GetValueOrDefault(label.Key) == label.Value))),
                Number(replicaSet.Status.Ready),
                Age(cluster, replicaSet, now),
            })),
        ["get", "services" or "service" or "svc"] => Table(
            ["NAME", "TYPE", "CLUSTER-IP", "EXTERNAL-IP", "PORT(S)", "AGE"],
            cluster.OfKind("Service").Select(service => new[]
            {
                service.Name,
                FactOf(service, "Type"),
                FactOf(service, "Cluster IP"),
                "<none>",
                FactOf(service, "Ports"),
                Age(cluster, service, now),
            })),
        ["get", "ingresses" or "ingress" or "ing"] => Table(
            ["NAME", "CLASS", "HOSTS", "ADDRESS", "PORTS", "AGE"],
            cluster.OfKind("Ingress").Select(ingress => new[]
            {
                ingress.Name,
                FactOf(ingress, "Class"),
                FactOf(ingress, "Host"),
                string.Join(",", cluster.OfKind("Node").Select(node => FactOf(node, "Internal IP"))),
                "80",
                Age(cluster, ingress, now),
            })),
        _ => null,
    };

    private static uint LivePods(FakeCluster cluster, Func<Entity, bool> matches) =>
        (uint)cluster.OfKind("Pod").Count(pod => pod.Status.Health != Health.Terminating && matches(pod));

    private static string FactOf(Entity entity, string key) =>
        entity.Facts.FirstOrDefault(fact => fact.Key == key)?.Value ?? "<none>";

    private static string Age(FakeCluster cluster, Entity entity, DateTimeOffset now)
    {
        var age = now - cluster.CreatedAt(entity.Id);
        return age switch
        {
            { TotalMinutes: < 2 } => $"{Number((uint)age.TotalSeconds)}s",
            { TotalMinutes: < 10, Seconds: > 0 } => $"{Number((uint)age.Minutes)}m{Number((uint)age.Seconds)}s",
            { TotalHours: < 3 } => $"{Number((uint)age.TotalMinutes)}m",
            { TotalHours: < 48 } => $"{Number((uint)age.TotalHours)}h",
            _ => $"{Number((uint)age.TotalDays)}d",
        };
    }

    private static string Number(uint value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Table(string[] header, IEnumerable<string[]> body)
    {
        List<string[]> rows = [header, .. body];
        var widths = header.Select((_, column) => rows.Max(row => row[column].Length) + ColumnGap).ToArray();
        var table = new StringBuilder();
        foreach (var row in rows)
        {
            for (var column = 0; column < row.Length - 1; column++)
            {
                table.Append(row[column].PadRight(widths[column]));
            }

            table.Append(row[^1]).Append('\n');
        }

        return table.ToString();
    }
}

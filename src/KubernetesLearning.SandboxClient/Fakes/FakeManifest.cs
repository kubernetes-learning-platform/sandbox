using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Google.Protobuf.Collections;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

internal static partial class FakeManifest
{
    private const string ServicePrefix = "Service ";

    public static string Write(FakeCluster cluster, Entity entity)
    {
        var yaml = new StringBuilder();
        yaml.Append(CultureInfo.InvariantCulture, $"apiVersion: {(entity.ApiGroup.Length > 0 ? $"{entity.ApiGroup}/" : "")}v1\n");
        yaml.Append(CultureInfo.InvariantCulture, $"kind: {entity.Kind}\nmetadata:\n");
        Map(yaml, 2, "labels", entity.Labels);
        yaml.Append(CultureInfo.InvariantCulture, $"  name: {entity.Name}\n");
        if (entity.Namespace.Length > 0)
        {
            yaml.Append(CultureInfo.InvariantCulture, $"  namespace: {entity.Namespace}\n");
        }

        yaml.Append(CultureInfo.InvariantCulture, $"  uid: {entity.Id}\n");
        switch (entity.Kind)
        {
            case "Node":
                Node(yaml, entity);
                break;
            case "Pod":
                yaml.Append("spec:\n");
                Containers(yaml, 2, entity);
                Field(yaml, 2, "nodeName", FactOf(entity, "Node"));
                yaml.Append("status:\n");
                Field(yaml, 2, "phase", entity.Status.Phase);
                Field(yaml, 2, "podIP", FactOf(entity, "Pod IP"));
                break;
            case "Deployment" or "ReplicaSet":
                Workload(yaml, entity);
                break;
            case "Service":
                yaml.Append("spec:\n");
                Field(yaml, 2, "clusterIP", FactOf(entity, "Cluster IP"));
                yaml.Append("  ports:\n  - port: 80\n    protocol: TCP\n    targetPort: 80\n");
                Map(yaml, 2, "selector", entity.Selector);
                Field(yaml, 2, "type", FactOf(entity, "Type"));
                break;
            case "Ingress":
                Ingress(yaml, entity, ServiceOf(cluster, entity));
                break;
            default:
                break;
        }

        return yaml.ToString();
    }

    private static void Node(StringBuilder yaml, Entity node)
    {
        yaml.Append("status:\n  addresses:\n");
        yaml.Append(CultureInfo.InvariantCulture, $"  - address: {FactOf(node, "Internal IP")}\n    type: InternalIP\n");
        yaml.Append(CultureInfo.InvariantCulture, $"  conditions:\n  - status: \"{node.Status.Phase == "Ready"}\"\n    type: Ready\n  nodeInfo:\n");
        Field(yaml, 4, "kubeletVersion", FactOf(node, "Kubelet"));
    }

    private static void Workload(StringBuilder yaml, Entity workload)
    {
        yaml.Append(CultureInfo.InvariantCulture, $"spec:\n  replicas: {workload.Status.Desired}\n  selector:\n");
        Map(yaml, 4, "matchLabels", workload.Selector);
        if (FactOf(workload, "Strategy") is { Length: > 0 } strategy)
        {
            yaml.Append(CultureInfo.InvariantCulture, $"  strategy:\n    type: {strategy}\n");
        }

        yaml.Append("  template:\n    metadata:\n");
        Map(yaml, 6, "labels", workload.Selector);
        yaml.Append("    spec:\n");
        Containers(yaml, 6, workload);
        yaml.Append(CultureInfo.InvariantCulture, $"status:\n  readyReplicas: {workload.Status.Ready}\n  replicas: {workload.Status.Desired}\n");
    }

    private static void Ingress(StringBuilder yaml, Entity ingress, string service)
    {
        yaml.Append("spec:\n");
        Field(yaml, 2, "ingressClassName", FactOf(ingress, "Class"));
        yaml.Append(CultureInfo.InvariantCulture, $"  rules:\n  - host: {FactOf(ingress, "Host")}\n    http:\n      paths:\n");
        yaml.Append(CultureInfo.InvariantCulture, $"      - backend:\n          service:\n            name: {service}\n            port:\n              number: 80\n");
        yaml.Append(CultureInfo.InvariantCulture, $"        path: {FactOf(ingress, "Path")}\n        pathType: Prefix\n");
    }

    private static void Containers(StringBuilder yaml, int indent, Entity entity)
    {
        var space = new string(' ', indent);
        yaml.Append(CultureInfo.InvariantCulture, $"{space}containers:\n{space}- image: {FactOf(entity, "Image")}\n{space}  name: web\n");
    }

    private static string ServiceOf(FakeCluster cluster, Entity ingress)
    {
        var route = cluster.EdgesFrom(ingress.Id).FirstOrDefault(edge => edge.Type == EdgeType.RoutesTo);
        return route is null ? ""
            : route.ToId.Length > 0 ? cluster.Get(route.ToId).Name
            : route.MissingTarget[ServicePrefix.Length..].Split('/')[^1];
    }

    private static string FactOf(Entity entity, string key) => entity.Facts.FirstOrDefault(fact => fact.Key == key)?.Value ?? "";

    private static void Field(StringBuilder yaml, int indent, string key, string value)
    {
        if (value.Length > 0)
        {
            yaml.Append(' ', indent).Append(CultureInfo.InvariantCulture, $"{key}: {Quoted(value)}\n");
        }
    }

    private static void Map(StringBuilder yaml, int indent, string key, MapField<string, string> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        yaml.Append(' ', indent).Append(CultureInfo.InvariantCulture, $"{key}:\n");
        foreach (var (name, value) in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            Field(yaml, indent + 2, name, value);
        }
    }

    private static string Quoted(string value) =>
        Plain().IsMatch(value) && !bool.TryParse(value, out _) && !double.TryParse(value, CultureInfo.InvariantCulture, out _)
            ? value
            : $"\"{value}\"";

    [GeneratedRegex(@"^[\w/]([\w./:+-]*\w)?$")]
    private static partial Regex Plain();
}

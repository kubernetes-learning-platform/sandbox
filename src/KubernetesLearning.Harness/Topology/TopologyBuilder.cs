using System.Globalization;
using KubernetesLearning.Harness.Watch;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Topology;

public sealed class TopologyBuilder
{
    private const string ControlPlaneLabel = "node-role.kubernetes.io/control-plane";

    private readonly Dictionary<string, Entity> entities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Edge> edges = new(StringComparer.Ordinal);
    private readonly HashSet<string> ownersInTrouble = new(StringComparer.Ordinal);

    private TopologyBuilder()
    {
    }

    public static (IReadOnlyDictionary<string, Entity> Entities, IReadOnlyDictionary<string, Edge> Edges) Build(ClusterWatch cluster)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        var builder = new TopologyBuilder();
        builder.Add(
            cluster.Nodes.List(),
            cluster.Pods.List(),
            cluster.ReplicaSets.List(),
            cluster.Deployments.List(),
            cluster.Services.List(),
            cluster.EndpointSlices.List(),
            cluster.Ingresses.List());
        return (builder.entities, builder.edges);
    }

    public static string EdgeId(EdgeType type, string fromId, string toId) => $"{TypeName(type)}:{fromId}:{toId}";

    private void Add(
        IReadOnlyList<KubeNode> nodes,
        IReadOnlyList<KubePod> pods,
        IReadOnlyList<KubeWorkload> replicaSets,
        IReadOnlyList<KubeWorkload> deployments,
        IReadOnlyList<KubeService> services,
        IReadOnlyList<KubeEndpointSlice> endpointSlices,
        IReadOnlyList<KubeIngress> ingresses)
    {
        var nodesByName = new Dictionary<string, KubeNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            nodesByName[node.Metadata.Name] = node;
            AddNode(node);
        }

        foreach (var pod in pods)
        {
            var node = pod.Spec?.NodeName is { Length: > 0 } name ? nodesByName.GetValueOrDefault(name) : null;
            AddPod(pod, node);
        }

        foreach (var replicaSet in replicaSets)
        {
            AddWorkload(replicaSet, "ReplicaSet", WorkloadStatusReader.ReadReplicaSet(replicaSet, IsInTrouble(replicaSet)));
        }

        foreach (var deployment in deployments)
        {
            AddWorkload(deployment, "Deployment", WorkloadStatusReader.ReadDeployment(deployment, IsInTrouble(deployment)));
        }

        var endpoints = endpointSlices.ToLookup(ServiceOf, slice => slice.Endpoints ?? []);
        var podsByNamespace = pods.ToLookup(pod => pod.Metadata.Namespace ?? string.Empty, StringComparer.Ordinal);
        foreach (var service in services)
        {
            var serviceNamespace = service.Metadata.Namespace ?? string.Empty;
            AddService(
                service,
                podsByNamespace[serviceNamespace],
                [.. endpoints[(serviceNamespace, service.Metadata.Name)].SelectMany(list => list)]);
        }

        var servicesByName = services.ToDictionary(
            service => (service.Metadata.Namespace ?? string.Empty, service.Metadata.Name), service => service.Metadata.Uid);
        foreach (var ingress in ingresses)
        {
            AddIngress(ingress, servicesByName);
        }

        AddOwners(pods);
        AddOwners(replicaSets);
        AddOwners(deployments);
    }

    private void AddNode(KubeNode node)
    {
        var ready = node.Ready;
        var cordoned = node.Spec?.Unschedulable == true;
        var entity = NewEntity(node.Metadata, "Node");
        entity.Status = new EntityStatus
        {
            Phase = ready is { IsTrue: true } ? "Ready" : "NotReady",
            Reason = ready is not { IsTrue: true } ? ready?.Reason ?? string.Empty : cordoned ? "SchedulingDisabled" : string.Empty,
            Health = ready is not { IsTrue: true } ? Health.Error : cordoned ? Health.Warning : Health.Ok,
        };
        if (node.Metadata.DeletionTimestamp is not null)
        {
            entity.Status.Health = Health.Terminating;
            entity.Status.Reason = "Terminating";
        }

        AddFact(entity, "Role", node.Metadata.Labels?.ContainsKey(ControlPlaneLabel) == true ? "control-plane" : "worker");
        AddFact(entity, "Internal IP", node.Status?.Addresses?.FirstOrDefault(address => address.Type == "InternalIP")?.Value);
        AddFact(entity, "Kubelet", node.Status?.NodeInfo?.KubeletVersion);
        entities[entity.Id] = entity;
    }

    private void AddPod(KubePod pod, KubeNode? node)
    {
        var entity = NewEntity(pod.Metadata, "Pod");
        entity.Status = PodStatusReader.Read(pod, node is null || node.Ready is { IsTrue: true });
        AddFact(entity, "Node", pod.Spec?.NodeName);
        AddFact(entity, "Pod IP", pod.Status?.PodIP);
        AddFact(entity, "Image", Images(pod.Spec));
        AddFact(entity, "Last exit", LastExit(pod));
        entities[entity.Id] = entity;
        if (node is not null)
        {
            AddEdge(EdgeType.RunsOn, entity.Id, node.Metadata.Uid, EdgeState.Ok);
        }

        if (entity.Status.Health is Health.Error or Health.Warning or Health.Unknown)
        {
            ownersInTrouble.UnionWith(OwnersOf(pod));
        }
    }

    private void AddWorkload(KubeWorkload workload, string kind, EntityStatus status)
    {
        var entity = NewEntity(workload.Metadata, kind);
        entity.ApiGroup = "apps";
        entity.Status = status;
        entity.Selector.Add(Copy(workload.Spec?.Selector?.MatchLabels));
        AddFact(entity, "Image", Images(workload.Spec?.Template?.Spec));
        AddFact(entity, "Strategy", workload.Spec?.Strategy?.Type);
        entities[entity.Id] = entity;
        if (ownersInTrouble.Contains(entity.Id))
        {
            ownersInTrouble.UnionWith(OwnersOf(workload));
        }
    }

    private void AddService(KubeService service, IEnumerable<KubePod> pods, IReadOnlyList<KubeEndpointSlice.Endpoint> endpoints)
    {
        var entity = NewEntity(service.Metadata, "Service");
        entity.Status = ExistingStatus(service.Metadata);
        entity.Selector.Add(Copy(service.Spec?.Selector));
        AddFact(entity, "Type", service.Spec?.Type);
        AddFact(entity, "Cluster IP", service.Spec?.ClusterIP);
        AddFact(entity, "Ports", string.Join(", ", (service.Spec?.Ports ?? []).Select(PortText)));
        AddFact(entity, "Endpoints", endpoints
            .Where(endpoint => endpoint.IsReady)
            .Select(endpoint => endpoint.TargetRef?.Uid ?? string.Empty)
            .Distinct(StringComparer.Ordinal)
            .Count()
            .ToString(CultureInfo.InvariantCulture));
        entities[entity.Id] = entity;

        if (service.Spec?.Selector is not { Count: > 0 } selector)
        {
            return;
        }

        var ready = endpoints
            .Where(endpoint => endpoint is { IsReady: true, TargetRef.Uid: not null })
            .Select(endpoint => endpoint.TargetRef!.Uid)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var pod in pods.Where(pod => Matches(selector, pod.Metadata.Labels)))
        {
            var state = ready.Contains(pod.Metadata.Uid) ? EdgeState.Ok : EdgeState.NotReady;
            AddEdge(EdgeType.Selects, entity.Id, pod.Metadata.Uid, state);
        }
    }

    private void AddIngress(KubeIngress ingress, Dictionary<(string Namespace, string Name), string> services)
    {
        var entity = NewEntity(ingress.Metadata, "Ingress");
        entity.ApiGroup = "networking.k8s.io";
        entity.Status = ExistingStatus(ingress.Metadata);
        AddFact(entity, "Class", ingress.Spec?.IngressClassName);
        AddFact(entity, "Host", Distinct((ingress.Spec?.Rules ?? []).Select(rule => rule.Host)));
        AddFact(entity, "Path", Distinct(ingress.Paths.Select(path => path.Path)));
        entities[entity.Id] = entity;
        foreach (var name in ingress.ServiceNames)
        {
            if (services.TryGetValue((entity.Namespace, name), out var serviceId))
            {
                AddEdge(EdgeType.RoutesTo, entity.Id, serviceId, EdgeState.Ok);
            }
            else
            {
                AddBrokenEdge(EdgeType.RoutesTo, entity.Id, $"Service {entity.Namespace}/{name}");
            }
        }
    }

    private void AddOwners(IEnumerable<IKubeObject> items)
    {
        foreach (var item in items)
        {
            foreach (var owner in OwnersOf(item).Where(entities.ContainsKey))
            {
                AddEdge(EdgeType.Owns, owner, item.Metadata.Uid, EdgeState.Ok);
            }
        }
    }

    private bool IsInTrouble(KubeWorkload workload) => ownersInTrouble.Contains(workload.Metadata.Uid);

    private void AddEdge(EdgeType type, string fromId, string toId, EdgeState state)
    {
        var id = EdgeId(type, fromId, toId);
        edges[id] = new Edge { Id = id, Type = type, FromId = fromId, ToId = toId, State = state };
    }

    private void AddBrokenEdge(EdgeType type, string fromId, string missingTarget)
    {
        var id = EdgeId(type, fromId, missingTarget);
        edges[id] = new Edge { Id = id, Type = type, FromId = fromId, MissingTarget = missingTarget, State = EdgeState.Broken };
    }

    private static EntityStatus ExistingStatus(KubeMetadata metadata) => metadata.DeletionTimestamp is null
        ? new EntityStatus { Health = Health.Ok }
        : new EntityStatus { Health = Health.Terminating, Reason = "Terminating" };

    private static string Distinct(IEnumerable<string?> values) =>
        string.Join(", ", values.Where(value => !string.IsNullOrEmpty(value)).Distinct(StringComparer.Ordinal));

    private static Entity NewEntity(KubeMetadata metadata, string kind)
    {
        var entity = new Entity
        {
            Id = metadata.Uid,
            Kind = kind,
            Namespace = metadata.Namespace ?? string.Empty,
            Name = metadata.Name,
        };
        entity.Labels.Add(Copy(metadata.Labels));
        return entity;
    }

    private static Dictionary<string, string> Copy(IReadOnlyDictionary<string, string>? values) =>
        values is null ? [] : new Dictionary<string, string>(values, StringComparer.Ordinal);

    private static IEnumerable<string> OwnersOf(IKubeObject item) =>
        (item.Metadata.OwnerReferences ?? []).Select(owner => owner.Uid);

    private static (string Namespace, string Name) ServiceOf(KubeEndpointSlice slice) =>
        (slice.Metadata.Namespace ?? string.Empty, slice.Metadata.Labels?.GetValueOrDefault(KubeEndpointSlice.ServiceNameLabel) ?? string.Empty);

    private static bool Matches(IReadOnlyDictionary<string, string> selector, IReadOnlyDictionary<string, string>? labels) =>
        labels is not null && selector.All(wanted => labels.TryGetValue(wanted.Key, out var value) && value == wanted.Value);

    private static string? Images(KubePod.PodSpec? spec) =>
        spec?.Containers is { Count: > 0 } containers ? string.Join(", ", containers.Select(container => container.Image)) : null;

    private static string? LastExit(KubePod pod) =>
        (pod.Status?.ContainerStatuses ?? [])
            .Select(container => container.LastState?.Terminated ?? container.State?.Terminated)
            .FirstOrDefault(ended => ended is not null) is { } last
            ? $"{last.Reason ?? "Ended"}, exit code {last.ExitCode.ToString(CultureInfo.InvariantCulture)}"
            : null;

    private static string PortText(KubeService.ServicePort port) => port.NodePort > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{port.Port}:{port.NodePort}/{port.Protocol}")
        : string.Create(CultureInfo.InvariantCulture, $"{port.Port}/{port.Protocol}");

    private static void AddFact(Entity entity, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            entity.Facts.Add(new Fact { Key = key, Value = value });
        }
    }

    private static string TypeName(EdgeType type) => type switch
    {
        EdgeType.Owns => "owns",
        EdgeType.RunsOn => "runs_on",
        EdgeType.Selects => "selects",
        EdgeType.RoutesTo => "routes_to",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The harness doesn't make this edge."),
    };
}

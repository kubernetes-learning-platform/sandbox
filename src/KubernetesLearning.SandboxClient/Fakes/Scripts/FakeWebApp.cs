using System.Globalization;
using KubernetesLearning.V1;
using static KubernetesLearning.SandboxClient.Fakes.FakeTopology;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed class FakeWebApp
{
    public const string Namespace = "default";
    public const string App = "web";
    public const uint Replicas = 3;

    private const string KubeletVersion = "v1.34.2+k3s1";

    private static readonly string[] nodeNames = ["cp", "w1", "w2"];

    private readonly string sandboxId;
    private readonly string appNamespace;
    private readonly Dictionary<string, uint> eventCounts = new(StringComparer.Ordinal);
    private int nextGeneration;

    public FakeWebApp(string sandboxId, string appNamespace = Namespace)
    {
        this.sandboxId = sandboxId;
        this.appNamespace = appNamespace;
        DeploymentId = FakeIds.Uid($"{sandboxId}/deployment/{App}");
        ServiceId = FakeIds.Uid($"{sandboxId}/service/{App}");
    }

    public static IReadOnlyList<string> Nodes => nodeNames;

    public string DeploymentId { get; }

    public string ServiceId { get; }

    public FakeReplicaSet ReplicaSet(int revision, string image)
    {
        var seed = revision == 1 ? $"{sandboxId}/replicaset/{App}" : $"{sandboxId}/replicaset/{App}/{revision}";
        var hash = FakeIds.NameSuffix(seed, 10);
        var name = $"{App}-{hash}";
        return new FakeReplicaSet(FakeIds.Uid($"{sandboxId}/replicaset/{name}"), name, hash, image);
    }

    public FakePod NewPod(FakeReplicaSet replicaSet, string node)
    {
        var generation = nextGeneration++;
        var name = $"{replicaSet.Name}-{FakeIds.NameSuffix($"{sandboxId}/pod/{generation}", 5)}";
        var nodeIndex = Array.IndexOf(nodeNames, node);
        return new FakePod(FakeIds.Uid($"{sandboxId}/pod/{name}"), name, node, $"10.42.{nodeIndex}.{10 + (generation % 240)}", replicaSet);
    }

    public string NodeId(string node) => FakeIds.Uid($"{sandboxId}/node/{node}");

    public List<FakePod> Seed(FakeCluster cluster, FakeReplicaSet replicaSet, bool withService = true)
    {
        for (var i = 0; i < nodeNames.Length; i++)
        {
            cluster.Upsert(NodeEntity(i));
        }

        cluster.Upsert(DeploymentEntity(replicaSet.Image));
        cluster.Upsert(ReplicaSetEntity(replicaSet, Replicas, Replicas, Health.Ok));
        cluster.Upsert(Edge(EdgeType.Owns, DeploymentId, replicaSet.Id));
        if (withService)
        {
            cluster.Upsert(ServiceEntity());
        }

        var pods = new List<FakePod>();
        foreach (var node in nodeNames)
        {
            var pod = NewPod(replicaSet, node);
            pods.Add(pod);
            cluster.Upsert(PodEntity(pod));
            cluster.Upsert(Edge(EdgeType.Owns, replicaSet.Id, pod.Id));
            cluster.Upsert(Edge(EdgeType.RunsOn, pod.Id, NodeId(pod.Node)));
            if (withService)
            {
                cluster.Upsert(Edge(EdgeType.Selects, ServiceId, pod.Id));
            }
        }

        return pods;
    }

    public void AddService(FakeCluster cluster, IEnumerable<FakePod> pods)
    {
        cluster.Upsert(ServiceEntity());
        foreach (var pod in pods)
        {
            cluster.Upsert(Edge(EdgeType.Selects, ServiceId, pod.Id));
        }
    }

    public void AddReplicaSet(FakeCluster cluster, FakeReplicaSet replicaSet)
    {
        cluster.Upsert(ReplicaSetEntity(replicaSet, 0, 0, Health.Progressing));
        cluster.Upsert(Edge(EdgeType.Owns, DeploymentId, replicaSet.Id));
    }

    public void AddPendingPod(FakeCluster cluster, FakePod pod)
    {
        var created = PodEntity(pod);
        created.Status = new EntityStatus { Health = Health.Progressing, Phase = "Pending", Ready = 0, Desired = 1 };
        created.Facts.Clear();
        created.Facts.Add(Fact("Image", pod.ReplicaSet.Image));
        cluster.Upsert(created);
        cluster.Upsert(Edge(EdgeType.Owns, pod.ReplicaSet.Id, pod.Id));
        cluster.Upsert(Edge(EdgeType.Selects, ServiceId, pod.Id, EdgeState.NotReady));
    }

    public void SchedulePod(FakeCluster cluster, FakePod pod)
    {
        cluster.Update(pod.Id, entity =>
        {
            entity.Status.Reason = "ContainerCreating";
            SetFact(entity, "Node", pod.Node);
        });
        cluster.Upsert(Edge(EdgeType.RunsOn, pod.Id, NodeId(pod.Node)));
    }

    public void StartPod(FakeCluster cluster, FakePod pod)
    {
        cluster.Update(pod.Id, entity =>
        {
            entity.Status.Health = Health.Ok;
            entity.Status.Phase = "Running";
            entity.Status.Reason = "";
            entity.Status.Ready = 1;
            SetFact(entity, "Pod IP", pod.Ip);
        });
        cluster.Upsert(Edge(EdgeType.Selects, ServiceId, pod.Id));
    }

    public void TerminatePod(FakeCluster cluster, FakePod pod)
    {
        cluster.Update(pod.Id, entity =>
        {
            entity.Status.Health = Health.Terminating;
            entity.Status.Reason = "Terminating";
            entity.Status.Ready = 0;
        });
        cluster.Upsert(Edge(EdgeType.Selects, ServiceId, pod.Id, EdgeState.NotReady));
    }

    public void SetDeployment(FakeCluster cluster, uint ready, Health health, string phase, string reason = "") =>
        cluster.Update(DeploymentId, deployment =>
        {
            deployment.Status.Health = health;
            deployment.Status.Phase = phase;
            deployment.Status.Reason = reason;
            deployment.Status.Ready = ready;
        });

    public void SetDeploymentImage(FakeCluster cluster, string image) =>
        cluster.Update(DeploymentId, deployment => SetFact(deployment, "Image", image));

    public static void SetReplicaSet(FakeCluster cluster, FakeReplicaSet replicaSet, uint ready, uint desired, Health health) =>
        cluster.Update(replicaSet.Id, entity =>
        {
            entity.Status.Health = health;
            entity.Status.Ready = ready;
            entity.Status.Desired = desired;
        });

    public void SetEndpoints(FakeCluster cluster, uint endpoints) =>
        cluster.Update(ServiceId, service => SetFact(service, "Endpoints", endpoints.ToString(CultureInfo.InvariantCulture)));

    public void SetNode(FakeCluster cluster, string node, bool ready) =>
        cluster.Update(NodeId(node), entity =>
        {
            entity.Status.Health = ready ? Health.Ok : Health.Error;
            entity.Status.Phase = ready ? "Ready" : "NotReady";
            entity.Status.Reason = ready ? "" : "NodeStatusUnknown";
        });

    public ClusterEvent PodEvent(FakePod pod, DateTimeOffset at, string reason, string message, bool warning = false) =>
        Record($"{sandboxId}/event/{pod.Name}/{reason}", at, pod.Id, reason, message, warning);

    public ClusterEvent CreatedEvent(FakePod pod, DateTimeOffset at) =>
        Record($"{sandboxId}/event/{pod.ReplicaSet.Name}/{pod.Name}", at, pod.ReplicaSet.Id, "SuccessfulCreate", $"Created pod: {pod.Name}", warning: false);

    public ClusterEvent DeletedEvent(FakePod pod, DateTimeOffset at) =>
        Record($"{sandboxId}/event/{pod.ReplicaSet.Name}/{pod.Name}/deleted", at, pod.ReplicaSet.Id, "SuccessfulDelete", $"Deleted pod: {pod.Name}", warning: false);

    public ClusterEvent ScaledEvent(FakeReplicaSet replicaSet, uint from, uint to, DateTimeOffset at) =>
        Record(
            $"{sandboxId}/event/{App}/{replicaSet.Name}/{from}-{to}",
            at,
            DeploymentId,
            "ScalingReplicaSet",
            $"Scaled {(to > from ? "up" : "down")} replica set {replicaSet.Name} to {to} from {from}",
            warning: false);

    public ClusterEvent NodeEvent(string node, DateTimeOffset at, string reason, string message) =>
        Record($"{sandboxId}/event/node/{node}/{reason}", at, NodeId(node), reason, message, warning: false);

    private ClusterEvent Record(string seed, DateTimeOffset at, string involvedId, string reason, string message, bool warning)
    {
        var count = eventCounts.GetValueOrDefault(seed) + 1;
        eventCounts[seed] = count;
        var clusterEvent = Event(seed, at, involvedId, reason, message);
        clusterEvent.Count = count;
        clusterEvent.Warning = warning;
        return clusterEvent;
    }

    private Entity NodeEntity(int index)
    {
        var name = nodeNames[index];
        var controlPlane = index == 0;
        var node = new Entity
        {
            Id = NodeId(name),
            Kind = "Node",
            Name = name,
            Status = new EntityStatus { Health = Health.Ok, Phase = "Ready" },
            Labels =
            {
                ["kubernetes.io/hostname"] = name,
                ["kubernetes.io/os"] = "linux",
            },
            Facts =
            {
                Fact("Role", controlPlane ? "control-plane" : "worker"),
                Fact("Internal IP", $"10.10.0.{11 + index}"),
                Fact("Kubelet", KubeletVersion),
            },
        };
        if (controlPlane)
        {
            node.Labels["node-role.kubernetes.io/control-plane"] = "true";
        }

        return node;
    }

    private Entity DeploymentEntity(string image) => new()
    {
        Id = DeploymentId,
        Kind = "Deployment",
        ApiGroup = "apps",
        Namespace = appNamespace,
        Name = App,
        Status = new EntityStatus { Health = Health.Ok, Phase = "Available", Ready = Replicas, Desired = Replicas },
        Labels = { ["app"] = App },
        Selector = { ["app"] = App },
        Facts = { Fact("Image", image), Fact("Strategy", "RollingUpdate") },
    };

    private Entity ReplicaSetEntity(FakeReplicaSet replicaSet, uint ready, uint desired, Health health) => new()
    {
        Id = replicaSet.Id,
        Kind = "ReplicaSet",
        ApiGroup = "apps",
        Namespace = appNamespace,
        Name = replicaSet.Name,
        Status = new EntityStatus { Health = health, Ready = ready, Desired = desired },
        Labels = { ["app"] = App, ["pod-template-hash"] = replicaSet.Hash },
        Selector = { ["app"] = App, ["pod-template-hash"] = replicaSet.Hash },
        Facts = { Fact("Image", replicaSet.Image) },
    };

    private Entity ServiceEntity() => new()
    {
        Id = ServiceId,
        Kind = "Service",
        Namespace = appNamespace,
        Name = App,
        Status = new EntityStatus { Health = Health.Ok },
        Labels = { ["app"] = App },
        Selector = { ["app"] = App },
        Facts =
        {
            Fact("Type", "ClusterIP"),
            Fact("Cluster IP", "10.43.118.21"),
            Fact("Ports", "80/TCP"),
            Fact("Endpoints", Replicas.ToString(CultureInfo.InvariantCulture)),
        },
    };

    private Entity PodEntity(FakePod pod) => new()
    {
        Id = pod.Id,
        Kind = "Pod",
        Namespace = appNamespace,
        Name = pod.Name,
        Status = new EntityStatus { Health = Health.Ok, Phase = "Running", Ready = 1, Desired = 1 },
        Labels = { ["app"] = App, ["pod-template-hash"] = pod.ReplicaSet.Hash },
        Facts = { Fact("Node", pod.Node), Fact("Pod IP", pod.Ip), Fact("Image", pod.ReplicaSet.Image) },
    };
}

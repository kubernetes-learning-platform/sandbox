using KubernetesLearning.V1;
using static KubernetesLearning.SandboxClient.Fakes.FakeTopology;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed class SteadyScript : IFakeScript
{
    private const string Namespace = "default";
    private const string App = "web";
    private const string Image = "nginx:1.27";
    private const string KubeletVersion = "v1.34.2+k3s1";
    private const uint Replicas = 3;

    private static readonly string[] nodeNames = ["cp", "w1", "w2"];

    private readonly string sandboxId;
    private readonly string templateHash;
    private readonly string deploymentId;
    private readonly string replicaSetId;
    private readonly string serviceId;
    private readonly Queue<Pod> running = new();
    private Pod? leavingPod;
    private Pod? arrivingPod;
    private int nextGeneration;

    public SteadyScript(string sandboxId)
    {
        this.sandboxId = sandboxId;
        templateHash = FakeIds.NameSuffix($"{sandboxId}/replicaset/{App}", 10);
        deploymentId = FakeIds.Uid($"{sandboxId}/deployment/{App}");
        replicaSetId = FakeIds.Uid($"{sandboxId}/replicaset/{App}-{templateHash}");
        serviceId = FakeIds.Uid($"{sandboxId}/service/{App}");
        Steps =
        [
            new FakeStep(TimeSpan.FromSeconds(15), StartReplacing),
            new FakeStep(TimeSpan.FromSeconds(2), Schedule),
            new FakeStep(TimeSpan.FromSeconds(3), Run),
        ];
    }

    public IReadOnlyList<string> Nodes => nodeNames;

    public IReadOnlyList<FakeStep> Steps { get; }

    public void Seed(FakeCluster cluster)
    {
        for (var i = 0; i < nodeNames.Length; i++)
        {
            cluster.Upsert(NodeEntity(i));
        }

        cluster.Upsert(DeploymentEntity());
        cluster.Upsert(ReplicaSetEntity());
        cluster.Upsert(Edge(EdgeType.Owns, deploymentId, replicaSetId));
        cluster.Upsert(ServiceEntity());
        foreach (var node in nodeNames)
        {
            var pod = NewPod(node);
            running.Enqueue(pod);
            cluster.Upsert(PodEntity(pod));
            cluster.Upsert(Edge(EdgeType.Owns, replicaSetId, pod.Id));
            cluster.Upsert(Edge(EdgeType.RunsOn, pod.Id, NodeId(pod.Node)));
            cluster.Upsert(Edge(EdgeType.Selects, serviceId, pod.Id));
        }
    }

    private List<ClusterEvent> StartReplacing(FakeCluster cluster, DateTimeOffset at)
    {
        var leaving = running.Dequeue();
        var arriving = NewPod(leaving.Node);
        leavingPod = leaving;
        arrivingPod = arriving;

        cluster.Update(leaving.Id, pod =>
        {
            pod.Status.Health = Health.Terminating;
            pod.Status.Reason = "Terminating";
            pod.Status.Ready = 0;
        });
        cluster.Upsert(Edge(EdgeType.Selects, serviceId, leaving.Id, EdgeState.NotReady));

        var created = PodEntity(arriving);
        created.Status = new EntityStatus { Health = Health.Progressing, Phase = "Pending", Ready = 0, Desired = 1 };
        created.Facts.Clear();
        created.Facts.Add(Fact("Image", Image));
        cluster.Upsert(created);
        cluster.Upsert(Edge(EdgeType.Owns, replicaSetId, arriving.Id));
        cluster.Upsert(Edge(EdgeType.Selects, serviceId, arriving.Id, EdgeState.NotReady));
        SetReady(cluster, Replicas - 1);

        return
        [
            PodEvent(leaving, at, "Killing", $"Stopping container {App}"),
            Event($"{sandboxId}/event/{App}-{templateHash}/{arriving.Name}", at, replicaSetId, "SuccessfulCreate", $"Created pod: {arriving.Name}"),
        ];
    }

    private List<ClusterEvent> Schedule(FakeCluster cluster, DateTimeOffset at)
    {
        var arriving = Arriving;
        cluster.Remove(Leaving.Id);
        cluster.Update(arriving.Id, pod =>
        {
            pod.Status.Reason = "ContainerCreating";
            SetFact(pod, "Node", arriving.Node);
        });
        cluster.Upsert(Edge(EdgeType.RunsOn, arriving.Id, NodeId(arriving.Node)));
        leavingPod = null;

        return [PodEvent(arriving, at, "Scheduled", $"Successfully assigned {Namespace}/{arriving.Name} to {arriving.Node}")];
    }

    private List<ClusterEvent> Run(FakeCluster cluster, DateTimeOffset at)
    {
        var arriving = Arriving;
        cluster.Update(arriving.Id, pod =>
        {
            pod.Status.Health = Health.Ok;
            pod.Status.Phase = "Running";
            pod.Status.Reason = "";
            pod.Status.Ready = 1;
            SetFact(pod, "Pod IP", arriving.Ip);
        });
        cluster.Upsert(Edge(EdgeType.Selects, serviceId, arriving.Id));
        SetReady(cluster, Replicas);
        running.Enqueue(arriving);
        arrivingPod = null;

        return
        [
            PodEvent(arriving, at, "Pulled", $"Container image \"{Image}\" already present on machine"),
            PodEvent(arriving, at, "Created", $"Created container: {App}"),
            PodEvent(arriving, at, "Started", $"Started container {App}"),
        ];
    }

    private Pod Leaving => leavingPod ?? throw new InvalidOperationException("No pod is being replaced.");

    private Pod Arriving => arrivingPod ?? throw new InvalidOperationException("No replacement pod is starting.");

    private void SetReady(FakeCluster cluster, uint ready)
    {
        var settled = ready == Replicas;
        cluster.Update(deploymentId, deployment =>
        {
            deployment.Status.Health = settled ? Health.Ok : Health.Progressing;
            deployment.Status.Phase = settled ? "Available" : "Progressing";
            deployment.Status.Ready = ready;
        });
        cluster.Update(replicaSetId, replicaSet =>
        {
            replicaSet.Status.Health = settled ? Health.Ok : Health.Progressing;
            replicaSet.Status.Ready = ready;
        });
        cluster.Update(serviceId, service => SetFact(service, "Endpoints", ready.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private Pod NewPod(string node)
    {
        var generation = nextGeneration++;
        var name = $"{App}-{templateHash}-{FakeIds.NameSuffix($"{sandboxId}/pod/{generation}", 5)}";
        var nodeIndex = Array.IndexOf(nodeNames, node);
        return new Pod(FakeIds.Uid($"{sandboxId}/pod/{name}"), name, node, $"10.42.{nodeIndex}.{10 + (generation % 240)}");
    }

    private string NodeId(string node) => FakeIds.Uid($"{sandboxId}/node/{node}");

    private ClusterEvent PodEvent(Pod pod, DateTimeOffset at, string reason, string message) =>
        Event($"{sandboxId}/event/{pod.Name}/{reason}", at, pod.Id, reason, message);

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

    private Entity DeploymentEntity() => new()
    {
        Id = deploymentId,
        Kind = "Deployment",
        ApiGroup = "apps",
        Namespace = Namespace,
        Name = App,
        Status = new EntityStatus { Health = Health.Ok, Phase = "Available", Ready = Replicas, Desired = Replicas },
        Labels = { ["app"] = App },
        Selector = { ["app"] = App },
        Facts = { Fact("Image", Image), Fact("Strategy", "RollingUpdate") },
    };

    private Entity ReplicaSetEntity() => new()
    {
        Id = replicaSetId,
        Kind = "ReplicaSet",
        ApiGroup = "apps",
        Namespace = Namespace,
        Name = $"{App}-{templateHash}",
        Status = new EntityStatus { Health = Health.Ok, Ready = Replicas, Desired = Replicas },
        Labels = { ["app"] = App, ["pod-template-hash"] = templateHash },
        Selector = { ["app"] = App, ["pod-template-hash"] = templateHash },
        Facts = { Fact("Image", Image) },
    };

    private Entity ServiceEntity() => new()
    {
        Id = serviceId,
        Kind = "Service",
        Namespace = Namespace,
        Name = App,
        Status = new EntityStatus { Health = Health.Ok },
        Labels = { ["app"] = App },
        Selector = { ["app"] = App },
        Facts =
        {
            Fact("Type", "ClusterIP"),
            Fact("Cluster IP", "10.43.118.21"),
            Fact("Ports", "80/TCP"),
            Fact("Endpoints", Replicas.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        },
    };

    private Entity PodEntity(Pod pod) => new()
    {
        Id = pod.Id,
        Kind = "Pod",
        Namespace = Namespace,
        Name = pod.Name,
        Status = new EntityStatus { Health = Health.Ok, Phase = "Running", Ready = 1, Desired = 1 },
        Labels = { ["app"] = App, ["pod-template-hash"] = templateHash },
        Facts = { Fact("Node", pod.Node), Fact("Pod IP", pod.Ip), Fact("Image", Image) },
    };

    private sealed record Pod(string Id, string Name, string Node, string Ip);
}

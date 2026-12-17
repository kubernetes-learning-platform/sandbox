using KubernetesLearning.V1;
using static KubernetesLearning.SandboxClient.Fakes.FakeTopology;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed class NodeDownScript : IFakeScript
{
    private const string Image = "nginx:1.27";

    private static readonly string[] workers = ["w1", "w2"];
    private static readonly string[] placementOrder = ["w1", "w2", "cp"];

    private readonly FakeWebApp app;
    private readonly FakeReplicaSet replicaSet;
    private readonly List<FakePod> running = [];
    private readonly List<FakePod> stranded = [];
    private readonly List<FakePod> starting = [];
    private string? downNode;

    public NodeDownScript(string sandboxId)
    {
        app = new FakeWebApp(sandboxId);
        replicaSet = app.ReplicaSet(1, Image);
        Steps =
        [
            new FakeStep(TimeSpan.FromSeconds(15), TakeNodeDown),
            new FakeStep(TimeSpan.FromSeconds(10), Evict),
            new FakeStep(TimeSpan.FromSeconds(3), StartReplacements),
            new FakeStep(TimeSpan.FromSeconds(20), BringNodeBack),
        ];
    }

    public IReadOnlyList<string> Nodes => FakeWebApp.Nodes;

    public IReadOnlyList<FakeStep> Steps { get; }

    public void Seed(FakeCluster cluster) => running.AddRange(app.Seed(cluster, replicaSet));

    private string DownNode => downNode ?? throw new InvalidOperationException("No node is down.");

    private List<ClusterEvent> TakeNodeDown(FakeCluster cluster, DateTimeOffset at)
    {
        var node = workers
            .OrderByDescending(worker => running.Count(pod => pod.Node == worker))
            .ThenByDescending(worker => worker, StringComparer.Ordinal)
            .First();
        downNode = node;
        app.SetNode(cluster, node, ready: false);

        List<ClusterEvent> events = [app.NodeEvent(node, at, "NodeNotReady", $"Node {node} status is now: NodeNotReady")];
        foreach (var pod in running.Where(pod => pod.Node == node))
        {
            cluster.Update(pod.Id, entity =>
            {
                entity.Status.Health = Health.Unknown;
                entity.Status.Reason = "NodeNotReady";
                entity.Status.Ready = 0;
            });
            cluster.Upsert(Edge(EdgeType.Selects, app.ServiceId, pod.Id, EdgeState.NotReady));
            events.Add(app.PodEvent(pod, at, "NodeNotReady", "Node is not ready", warning: true));
        }

        SetReady(cluster, (uint)running.Count(pod => pod.Node != node));
        return events;
    }

    private List<ClusterEvent> Evict(FakeCluster cluster, DateTimeOffset at)
    {
        var node = DownNode;
        List<ClusterEvent> events = [];
        foreach (var pod in running.Where(pod => pod.Node == node).ToList())
        {
            running.Remove(pod);
            stranded.Add(pod);
            app.TerminatePod(cluster, pod);
            events.Add(app.PodEvent(pod, at, "TaintManagerEviction", $"Marking for deletion Pod {FakeWebApp.Namespace}/{pod.Name}"));

            var replacement = app.NewPod(replicaSet, LeastLoaded(node));
            starting.Add(replacement);
            app.AddPendingPod(cluster, replacement);
            app.SchedulePod(cluster, replacement);
            events.Add(app.CreatedEvent(replacement, at));
            events.Add(app.PodEvent(replacement, at, "Scheduled", $"Successfully assigned {FakeWebApp.Namespace}/{replacement.Name} to {replacement.Node}"));
        }

        return events;
    }

    private List<ClusterEvent> StartReplacements(FakeCluster cluster, DateTimeOffset at)
    {
        List<ClusterEvent> events = [];
        foreach (var pod in starting)
        {
            app.StartPod(cluster, pod);
            running.Add(pod);
            events.Add(app.PodEvent(pod, at, "Pulled", $"Container image \"{Image}\" already present on machine"));
            events.Add(app.PodEvent(pod, at, "Created", $"Created container: {FakeWebApp.App}"));
            events.Add(app.PodEvent(pod, at, "Started", $"Started container {FakeWebApp.App}"));
        }

        starting.Clear();
        SetReady(cluster, (uint)running.Count);
        return events;
    }

    private List<ClusterEvent> BringNodeBack(FakeCluster cluster, DateTimeOffset at)
    {
        var node = DownNode;
        app.SetNode(cluster, node, ready: true);
        foreach (var pod in stranded)
        {
            cluster.Remove(pod.Id);
        }

        stranded.Clear();
        downNode = null;
        return [app.NodeEvent(node, at, "NodeReady", $"Node {node} status is now: NodeReady")];
    }

    private string LeastLoaded(string excluded) => placementOrder
        .Where(node => node != excluded)
        .OrderBy(node => running.Count(pod => pod.Node == node) + starting.Count(pod => pod.Node == node))
        .First();

    private void SetReady(FakeCluster cluster, uint ready)
    {
        var settled = ready == FakeWebApp.Replicas;
        app.SetDeployment(
            cluster,
            ready,
            settled ? Health.Ok : Health.Warning,
            settled ? "Available" : "Unavailable",
            settled ? "" : "MinimumReplicasUnavailable");
        FakeWebApp.SetReplicaSet(cluster, replicaSet, ready, FakeWebApp.Replicas, settled ? Health.Ok : Health.Warning);
        app.SetEndpoints(cluster, ready);
    }
}

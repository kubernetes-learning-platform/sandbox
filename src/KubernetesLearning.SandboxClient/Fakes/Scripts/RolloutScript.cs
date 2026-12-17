using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed class RolloutScript : IFakeScript
{
    private const string FirstImage = "nginx:1.27";
    private const string SecondImage = "nginx:1.28";

    private readonly FakeWebApp app;
    private readonly HashSet<string> replicaSetsShown = new(StringComparer.Ordinal);
    private readonly Queue<FakePod> outgoing = new();
    private readonly List<FakePod> incoming = [];
    private FakeReplicaSet from;
    private FakeReplicaSet to;
    private FakePod? surgingPod;
    private FakePod? leavingPod;

    public RolloutScript(string sandboxId)
    {
        app = new FakeWebApp(sandboxId);
        from = app.ReplicaSet(1, FirstImage);
        to = app.ReplicaSet(2, SecondImage);
        Steps =
        [
            new FakeStep(TimeSpan.FromSeconds(15), Begin),
            new FakeStep(TimeSpan.FromSeconds(3), Promote),
            new FakeStep(TimeSpan.FromSeconds(2), RemoveLeaving),
            new FakeStep(TimeSpan.FromSeconds(2), Surge),
            new FakeStep(TimeSpan.FromSeconds(3), Promote),
            new FakeStep(TimeSpan.FromSeconds(2), RemoveLeaving),
            new FakeStep(TimeSpan.FromSeconds(2), Surge),
            new FakeStep(TimeSpan.FromSeconds(3), Promote),
            new FakeStep(TimeSpan.FromSeconds(2), Finish),
        ];
    }

    public IReadOnlyList<string> Nodes => FakeWebApp.Nodes;

    public IReadOnlyList<FakeStep> Steps { get; }

    public void Seed(FakeCluster cluster)
    {
        replicaSetsShown.Add(from.Id);
        foreach (var pod in app.Seed(cluster, from))
        {
            outgoing.Enqueue(pod);
        }
    }

    private IReadOnlyList<ClusterEvent> Begin(FakeCluster cluster, DateTimeOffset at)
    {
        app.SetDeploymentImage(cluster, to.Image);
        app.SetDeployment(cluster, FakeWebApp.Replicas, Health.Progressing, "Progressing");
        if (replicaSetsShown.Add(to.Id))
        {
            app.AddReplicaSet(cluster, to);
        }

        return Surge(cluster, at);
    }

    private IReadOnlyList<ClusterEvent> Surge(FakeCluster cluster, DateTimeOffset at)
    {
        var pod = app.NewPod(to, outgoing.Peek().Node);
        surgingPod = pod;
        var ready = (uint)incoming.Count;
        FakeWebApp.SetReplicaSet(cluster, to, ready, ready + 1, Health.Progressing);
        app.AddPendingPod(cluster, pod);
        app.SchedulePod(cluster, pod);

        return
        [
            app.ScaledEvent(to, ready, ready + 1, at),
            app.CreatedEvent(pod, at),
            app.PodEvent(pod, at, "Scheduled", $"Successfully assigned {FakeWebApp.Namespace}/{pod.Name} to {pod.Node}"),
        ];
    }

    private IReadOnlyList<ClusterEvent> Promote(FakeCluster cluster, DateTimeOffset at)
    {
        var arriving = surgingPod ?? throw new InvalidOperationException("No new pod is starting.");
        app.StartPod(cluster, arriving);
        incoming.Add(arriving);
        surgingPod = null;
        var ready = (uint)incoming.Count;
        FakeWebApp.SetReplicaSet(cluster, to, ready, ready, ready == FakeWebApp.Replicas ? Health.Ok : Health.Progressing);

        var leaving = outgoing.Dequeue();
        leavingPod = leaving;
        var remaining = (uint)outgoing.Count;
        app.TerminatePod(cluster, leaving);
        FakeWebApp.SetReplicaSet(cluster, from, remaining, remaining, Health.Ok);

        return
        [
            app.PodEvent(arriving, at, "Pulled", $"Container image \"{to.Image}\" already present on machine"),
            app.PodEvent(arriving, at, "Created", $"Created container: {FakeWebApp.App}"),
            app.PodEvent(arriving, at, "Started", $"Started container {FakeWebApp.App}"),
            app.ScaledEvent(from, remaining + 1, remaining, at),
            app.DeletedEvent(leaving, at),
            app.PodEvent(leaving, at, "Killing", $"Stopping container {FakeWebApp.App}"),
        ];
    }

    private IReadOnlyList<ClusterEvent> RemoveLeaving(FakeCluster cluster, DateTimeOffset at)
    {
        var leaving = leavingPod ?? throw new InvalidOperationException("No old pod is terminating.");
        cluster.Remove(leaving.Id);
        leavingPod = null;
        return [];
    }

    private IReadOnlyList<ClusterEvent> Finish(FakeCluster cluster, DateTimeOffset at)
    {
        RemoveLeaving(cluster, at);
        app.SetDeployment(cluster, FakeWebApp.Replicas, Health.Ok, "Available");
        foreach (var pod in incoming)
        {
            outgoing.Enqueue(pod);
        }

        incoming.Clear();
        (from, to) = (to, from);
        return [];
    }
}

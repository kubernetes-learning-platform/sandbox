using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed class SteadyScript : IFakeScript
{
    private const string Image = "nginx:1.27";

    private readonly FakeWebApp app;
    private readonly FakeReplicaSet replicaSet;
    private readonly Queue<FakePod> running = new();
    private FakePod? leavingPod;
    private FakePod? arrivingPod;

    public SteadyScript(string sandboxId)
    {
        app = new FakeWebApp(sandboxId);
        replicaSet = app.ReplicaSet(1, Image);
        Steps =
        [
            new FakeStep(TimeSpan.FromSeconds(15), StartReplacing),
            new FakeStep(TimeSpan.FromSeconds(2), Schedule),
            new FakeStep(TimeSpan.FromSeconds(3), Run),
        ];
    }

    public IReadOnlyList<string> Nodes => FakeWebApp.Nodes;

    public IReadOnlyList<FakeStep> Steps { get; }

    public void Seed(FakeCluster cluster)
    {
        foreach (var pod in app.Seed(cluster, replicaSet))
        {
            running.Enqueue(pod);
        }
    }

    private List<ClusterEvent> StartReplacing(FakeCluster cluster, DateTimeOffset at)
    {
        var leaving = running.Dequeue();
        var arriving = app.NewPod(replicaSet, leaving.Node);
        leavingPod = leaving;
        arrivingPod = arriving;

        app.TerminatePod(cluster, leaving);
        app.AddPendingPod(cluster, arriving);
        SetReady(cluster, FakeWebApp.Replicas - 1);

        return
        [
            app.PodEvent(leaving, at, "Killing", $"Stopping container {FakeWebApp.App}"),
            app.CreatedEvent(arriving, at),
        ];
    }

    private List<ClusterEvent> Schedule(FakeCluster cluster, DateTimeOffset at)
    {
        var arriving = Arriving;
        cluster.Remove(Leaving.Id);
        app.SchedulePod(cluster, arriving);
        leavingPod = null;

        return [app.PodEvent(arriving, at, "Scheduled", $"Successfully assigned {FakeWebApp.Namespace}/{arriving.Name} to {arriving.Node}")];
    }

    private List<ClusterEvent> Run(FakeCluster cluster, DateTimeOffset at)
    {
        var arriving = Arriving;
        app.StartPod(cluster, arriving);
        SetReady(cluster, FakeWebApp.Replicas);
        running.Enqueue(arriving);
        arrivingPod = null;

        return
        [
            app.PodEvent(arriving, at, "Pulled", $"Container image \"{Image}\" already present on machine"),
            app.PodEvent(arriving, at, "Created", $"Created container: {FakeWebApp.App}"),
            app.PodEvent(arriving, at, "Started", $"Started container {FakeWebApp.App}"),
        ];
    }

    private FakePod Leaving => leavingPod ?? throw new InvalidOperationException("No pod is being replaced.");

    private FakePod Arriving => arrivingPod ?? throw new InvalidOperationException("No replacement pod is starting.");

    private void SetReady(FakeCluster cluster, uint ready)
    {
        var settled = ready == FakeWebApp.Replicas;
        app.SetDeployment(cluster, ready, settled ? Health.Ok : Health.Progressing, settled ? "Available" : "Progressing");
        FakeWebApp.SetReplicaSet(cluster, replicaSet, ready, FakeWebApp.Replicas, settled ? Health.Ok : Health.Progressing);
        app.SetEndpoints(cluster, ready);
    }
}

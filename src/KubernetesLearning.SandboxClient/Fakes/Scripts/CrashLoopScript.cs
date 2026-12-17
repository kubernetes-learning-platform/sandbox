using KubernetesLearning.V1;
using static KubernetesLearning.SandboxClient.Fakes.FakeTopology;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed class CrashLoopScript : IFakeScript
{
    private const string Image = "nginx:1.27";

    private readonly FakeWebApp app;
    private readonly FakeReplicaSet replicaSet;
    private FakePod? crashingPod;
    private uint restarts;

    public CrashLoopScript(string sandboxId)
    {
        app = new FakeWebApp(sandboxId);
        replicaSet = app.ReplicaSet(1, Image);
        Steps =
        [
            new FakeStep(TimeSpan.FromSeconds(15), Crash),
            new FakeStep(TimeSpan.FromSeconds(2), BackOff),
            new FakeStep(TimeSpan.FromSeconds(10), Crash),
            new FakeStep(TimeSpan.FromSeconds(2), BackOff),
            new FakeStep(TimeSpan.FromSeconds(20), Crash),
            new FakeStep(TimeSpan.FromSeconds(2), BackOff),
            new FakeStep(TimeSpan.FromSeconds(20), Recover),
        ];
    }

    public IReadOnlyList<string> Nodes => FakeWebApp.Nodes;

    public IReadOnlyList<FakeStep> Steps { get; }

    public void Seed(FakeCluster cluster) => crashingPod = app.Seed(cluster, replicaSet)[1];

    private FakePod Pod => crashingPod ?? throw new InvalidOperationException("The script has not been seeded.");

    private List<ClusterEvent> Crash(FakeCluster cluster, DateTimeOffset at)
    {
        var pod = Pod;
        var firstCrash = restarts % 3 == 0;
        restarts++;
        cluster.Update(pod.Id, entity =>
        {
            entity.Status.Health = Health.Error;
            entity.Status.Reason = "Error";
            entity.Status.Ready = 0;
            entity.Status.Restarts = restarts;
            SetFact(entity, "Last exit", "Error, exit code 1");
        });
        cluster.Upsert(Edge(EdgeType.Selects, app.ServiceId, pod.Id, EdgeState.NotReady));
        if (firstCrash)
        {
            SetReady(cluster, FakeWebApp.Replicas - 1);
        }

        List<ClusterEvent> events = firstCrash
            ? []
            :
            [
                app.PodEvent(pod, at, "Pulled", $"Container image \"{Image}\" already present on machine"),
                app.PodEvent(pod, at, "Created", $"Created container: {FakeWebApp.App}"),
                app.PodEvent(pod, at, "Started", $"Started container {FakeWebApp.App}"),
            ];
        events.Add(BackOffEvent(pod, at));
        return events;
    }

    private List<ClusterEvent> BackOff(FakeCluster cluster, DateTimeOffset at)
    {
        var pod = Pod;
        cluster.Update(pod.Id, entity => entity.Status.Reason = "CrashLoopBackOff");
        return [BackOffEvent(pod, at)];
    }

    private List<ClusterEvent> Recover(FakeCluster cluster, DateTimeOffset at)
    {
        var pod = Pod;
        cluster.Update(pod.Id, entity =>
        {
            entity.Status.Health = Health.Ok;
            entity.Status.Reason = "";
            entity.Status.Ready = 1;
        });
        cluster.Upsert(Edge(EdgeType.Selects, app.ServiceId, pod.Id));
        SetReady(cluster, FakeWebApp.Replicas);

        return
        [
            app.PodEvent(pod, at, "Pulled", $"Container image \"{Image}\" already present on machine"),
            app.PodEvent(pod, at, "Created", $"Created container: {FakeWebApp.App}"),
            app.PodEvent(pod, at, "Started", $"Started container {FakeWebApp.App}"),
        ];
    }

    private ClusterEvent BackOffEvent(FakePod pod, DateTimeOffset at) =>
        app.PodEvent(pod, at, "BackOff", $"Back-off restarting failed container {FakeWebApp.App} in pod {pod.Name}", warning: true);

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

using KubernetesLearning.V1;
using static KubernetesLearning.SandboxClient.Fakes.FakeTopology;

namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed class ScenarioScript : IFakeScenario
{
    private const string Image = "nginx:1.30";
    private const string Namespace = "shop";

    private readonly FakeWebApp app;
    private readonly FakeReplicaSet replicaSet;
    private readonly string ingressId;
    private IReadOnlyList<FakePod> pods = [];

    public ScenarioScript(string sandboxId)
    {
        app = new FakeWebApp(sandboxId, Namespace);
        replicaSet = app.ReplicaSet(1, Image);
        ingressId = FakeIds.Uid($"{sandboxId}/ingress/{FakeWebApp.App}");
    }

    public IReadOnlyList<string> Nodes => FakeWebApp.Nodes;

    public IReadOnlyList<FakeStep> Steps { get; } = [];

    public bool IsSolved { get; private set; }

    public void Seed(FakeCluster cluster)
    {
        pods = app.Seed(cluster, replicaSet, withService: false);
        cluster.Upsert(IngressEntity());
        cluster.Upsert(MissingService());
    }

    public void Solve(FakeCluster cluster)
    {
        IsSolved = true;
        app.AddService(cluster, pods);
        cluster.RemoveEdge(MissingService().Id);
        cluster.Upsert(Edge(EdgeType.RoutesTo, ingressId, app.ServiceId));
    }

    public void Break(FakeCluster cluster)
    {
        IsSolved = false;
        cluster.Remove(app.ServiceId);
        cluster.Upsert(MissingService());
    }

    private Edge MissingService() => BrokenEdge(EdgeType.RoutesTo, ingressId, $"Service {Namespace}/{FakeWebApp.App}");

    private Entity IngressEntity() => new()
    {
        Id = ingressId,
        Kind = "Ingress",
        ApiGroup = "networking.k8s.io",
        Namespace = Namespace,
        Name = FakeWebApp.App,
        Status = new EntityStatus { Health = Health.Ok },
        Facts = { Fact("Class", "traefik"), Fact("Host", "shop.localhost"), Fact("Path", "/") },
    };
}

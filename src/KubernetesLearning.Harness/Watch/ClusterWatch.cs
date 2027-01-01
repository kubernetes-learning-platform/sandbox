namespace KubernetesLearning.Harness.Watch;

public sealed class ClusterWatch
{
    private readonly IReadOnlyList<Func<CancellationToken, Task>> runs;

    public ClusterWatch(HttpClient api, Action changed, TimeProvider time)
    {
        Nodes = new KubeStore<KubeNode>(changed);
        Pods = new KubeStore<KubePod>(changed);
        Deployments = new KubeStore<KubeWorkload>(changed);
        ReplicaSets = new KubeStore<KubeWorkload>(changed);
        Services = new KubeStore<KubeService>(changed);
        EndpointSlices = new KubeStore<KubeEndpointSlice>(changed);
        Ingresses = new KubeStore<KubeIngress>(changed);
        Events = new KubeEventFeed(changed);

        var nodes = new KubeWatcher<KubeNode>("api/v1/nodes", KubeJson.Default.KubeNode, Nodes, api, time);
        var pods = new KubeWatcher<KubePod>("api/v1/pods", KubeJson.Default.KubePod, Pods, api, time);
        var deployments = new KubeWatcher<KubeWorkload>("apis/apps/v1/deployments", KubeJson.Default.KubeWorkload, Deployments, api, time);
        var replicaSets = new KubeWatcher<KubeWorkload>("apis/apps/v1/replicasets", KubeJson.Default.KubeWorkload, ReplicaSets, api, time);
        var services = new KubeWatcher<KubeService>("api/v1/services", KubeJson.Default.KubeService, Services, api, time);
        var endpointSlices = new KubeWatcher<KubeEndpointSlice>(
            "apis/discovery.k8s.io/v1/endpointslices", KubeJson.Default.KubeEndpointSlice, EndpointSlices, api, time);
        var ingresses = new KubeWatcher<KubeIngress>("apis/networking.k8s.io/v1/ingresses", KubeJson.Default.KubeIngress, Ingresses, api, time);
        var events = new KubeWatcher<KubeEvent>("api/v1/events", KubeJson.Default.KubeEvent, Events, api, time);

        Synced = Task.WhenAll(
            nodes.Synced, pods.Synced, deployments.Synced, replicaSets.Synced, services.Synced, endpointSlices.Synced, ingresses.Synced, events.Synced);
        runs =
        [
            nodes.RunAsync, pods.RunAsync, deployments.RunAsync, replicaSets.RunAsync, services.RunAsync, endpointSlices.RunAsync, ingresses.RunAsync, events.RunAsync,
        ];
    }

    public KubeStore<KubeNode> Nodes { get; }

    public KubeStore<KubePod> Pods { get; }

    public KubeStore<KubeWorkload> Deployments { get; }

    public KubeStore<KubeWorkload> ReplicaSets { get; }

    public KubeStore<KubeService> Services { get; }

    public KubeStore<KubeEndpointSlice> EndpointSlices { get; }

    public KubeStore<KubeIngress> Ingresses { get; }

    public KubeEventFeed Events { get; }

    public Task Synced { get; }

    public IReadOnlyList<Task> Start(CancellationToken cancellationToken) => [.. runs.Select(run => run(cancellationToken))];
}

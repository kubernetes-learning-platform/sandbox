using System.Collections.Concurrent;
using KubernetesLearning.Harness.Cluster;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.Harness.Watch;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Topology;

public sealed class StatePublisher
{
    private static readonly TimeSpan settleTime = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan restartPause = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<HarnessConnection, StateSubscriber> subscribers = new();
    private readonly WakeSignal changes = new();
    private readonly ClusterBootstrap bootstrap;
    private readonly TopologyModel model;
    private readonly TimeProvider time;

    public StatePublisher(ClusterBootstrap bootstrap, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        this.bootstrap = bootstrap;
        this.time = time;
        model = new TopologyModel(time);
        bootstrap.StatusChanged += (_, _) => WakeAll();
    }

    public async Task RunAsync(CancellationToken cancellationToken) =>
        await Attempt.UnlessCancelledAsync(
            async () =>
            {
                while (await bootstrap.Ready.WaitAsync(cancellationToken))
                {
                    var failure = await Attempt.RunAsync<Exception>(() => WatchClusterAsync(cancellationToken));
                    cancellationToken.ThrowIfCancellationRequested();
                    Log.Error($"watching the cluster failed, starting over: {failure}");
                    await Task.Delay(restartPause, time, cancellationToken);
                }
            },
            cancellationToken);

    public async Task ServeAsync(HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var subscriber = new StateSubscriber();
        subscribers[connection] = subscriber;
        await Attempt.UnlessCancelledAsync(() => SendStateAsync(connection, subscriber), connection.Closed);
        subscribers.TryRemove(connection, out _);
    }

    public void RequestSnapshot(HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (subscribers.TryGetValue(connection, out var subscriber))
        {
            subscriber.Restart();
        }
    }

    private async Task WatchClusterAsync(CancellationToken cancellationToken)
    {
        using var proxy = new KubeProxy(time);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var cluster = new ClusterWatch(proxy.Client, changes.Raise, time);
        Task[] running =
        [
            proxy.RunAsync(stopping.Token),
            .. cluster.Start(stopping.Token),
            Attempt.UnlessCancelledAsync(() => PublishChangesAsync(cluster, stopping.Token), stopping.Token),
        ];
        await Task.WhenAny(running);
        await stopping.CancelAsync();
        await Task.WhenAll(running);
    }

    private async Task PublishChangesAsync(ClusterWatch cluster, CancellationToken cancellationToken)
    {
        await cluster.Synced.WaitAsync(cancellationToken);
        Publish(cluster);
        Log.Info($"watching the cluster: {model.Current?.Entities.Count} entities, {model.Current?.Edges.Count} edges");
        while (true)
        {
            await changes.WaitAsync(cancellationToken);
            await Task.Delay(settleTime, time, cancellationToken);
            Publish(cluster);
        }
    }

    private void Publish(ClusterWatch cluster)
    {
        var fresh = cluster.Events.TakeFresh();
        var before = model.Current;
        model.Update(cluster);
        if (model.Current is not { } graph || (graph == before && fresh.Count == 0))
        {
            return;
        }

        foreach (var clusterEvent in fresh.Select(item => ClusterEvents.From(item, graph, time.GetUtcNow())))
        {
            foreach (var subscriber in subscribers.Values)
            {
                subscriber.Add(clusterEvent);
            }
        }

        WakeAll();
    }

    private async Task SendStateAsync(HarnessConnection connection, StateSubscriber subscriber)
    {
        ClusterStatus? sentStatus = null;
        TopologyGraph? sentGraph = null;
        while (true)
        {
            if (subscriber.TakeRestart())
            {
                (sentStatus, sentGraph) = (null, null);
            }

            if (bootstrap.Status is { } status && status != sentStatus)
            {
                await connection.SendAsync(new HarnessFrame { ClusterStatus = status });
                sentStatus = status;
            }

            if (model.Current is { } graph)
            {
                if (sentGraph is null)
                {
                    await connection.SendAsync(new HarnessFrame { Snapshot = graph.ToSnapshot() });
                }
                else if (sentGraph != graph)
                {
                    await connection.SendAsync(new HarnessFrame { Diff = graph.DiffFrom(sentGraph) });
                }

                sentGraph = graph;
                while (subscriber.Events.TryRead(out var clusterEvent))
                {
                    await connection.SendAsync(new HarnessFrame { ClusterEvent = clusterEvent });
                }
            }

            await subscriber.Wake.WaitAsync(connection.Closed);
        }
    }

    private void WakeAll()
    {
        foreach (var subscriber in subscribers.Values)
        {
            subscriber.Wake.Raise();
        }
    }
}

namespace KubernetesLearning.Harness.Watch;

public sealed class KubeEventFeed(Action changed) : IKubeSink<KubeEvent>
{
    private const int Capacity = 512;

    private readonly Lock gate = new();
    private readonly Queue<KubeEvent> fresh = new();
    private Dictionary<string, KubeEvent>? seen;

    public IReadOnlyList<KubeEvent> TakeFresh()
    {
        lock (gate)
        {
            KubeEvent[] taken = [.. fresh];
            fresh.Clear();
            return taken;
        }
    }

    public void Replace(IReadOnlyCollection<KubeEvent> items)
    {
        lock (gate)
        {
            var before = seen;
            seen = items.ToDictionary(item => item.Metadata.Uid, StringComparer.Ordinal);
            if (before is not null)
            {
                foreach (var item in items.Where(item => IsFresh(before, item)).OrderBy(item => item.At))
                {
                    Add(item);
                }
            }
        }

        changed();
    }

    public void Put(KubeEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            seen ??= new Dictionary<string, KubeEvent>(StringComparer.Ordinal);
            if (!IsFresh(seen, item))
            {
                return;
            }

            seen[item.Metadata.Uid] = item;
            Add(item);
        }

        changed();
    }

    public void Remove(KubeEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            seen?.Remove(item.Metadata.Uid);
        }
    }

    private static bool IsFresh(Dictionary<string, KubeEvent> seen, KubeEvent item) =>
        !seen.TryGetValue(item.Metadata.Uid, out var before) || before.Times != item.Times || before.At != item.At;

    private void Add(KubeEvent item)
    {
        if (fresh.Count == Capacity)
        {
            fresh.Dequeue();
        }

        fresh.Enqueue(item);
    }
}

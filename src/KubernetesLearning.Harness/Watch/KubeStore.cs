namespace KubernetesLearning.Harness.Watch;

public sealed class KubeStore<T>(Action changed) : IKubeSink<T>
    where T : IKubeObject
{
    private readonly Lock gate = new();
    private Dictionary<string, T> items = new(StringComparer.Ordinal);

    public IReadOnlyList<T> List()
    {
        lock (gate)
        {
            return [.. items.Values];
        }
    }

    public void Replace(IReadOnlyCollection<T> items)
    {
        var next = items.ToDictionary(item => item.Metadata.Uid, StringComparer.Ordinal);
        lock (gate)
        {
            this.items = next;
        }

        changed();
    }

    public void Put(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            items[item.Metadata.Uid] = item;
        }

        changed();
    }

    public void Remove(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            items.Remove(item.Metadata.Uid);
        }

        changed();
    }
}

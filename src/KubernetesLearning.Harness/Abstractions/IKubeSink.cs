namespace KubernetesLearning.Harness.Watch;

public interface IKubeSink<in T>
    where T : IKubeObject
{
    void Replace(IReadOnlyCollection<T> items);

    void Put(T item);

    void Remove(T item);
}

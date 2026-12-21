namespace KubernetesLearning.Harness.Watch;

public interface IKubeObject
{
    KubeMetadata Metadata { get; }
}

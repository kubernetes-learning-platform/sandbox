namespace KubernetesLearning.Harness.Watch;

public sealed record KubeEvent(
    KubeMetadata Metadata,
    KubeEvent.Involved? InvolvedObject,
    string? Type,
    string? Reason,
    string? Message,
    uint? Count,
    DateTimeOffset? LastTimestamp,
    DateTimeOffset? EventTime,
    KubeEvent.EventSeries? Series) : IKubeObject
{
    public uint Times => Math.Max(Series?.Count ?? Count ?? 1, 1);

    public DateTimeOffset? At => Series?.LastObservedTime ?? LastTimestamp ?? EventTime ?? Metadata.CreationTimestamp;

    public sealed record Involved(string? Kind, string? Name, string? Uid);

    public sealed record EventSeries(uint Count, DateTimeOffset? LastObservedTime);
}

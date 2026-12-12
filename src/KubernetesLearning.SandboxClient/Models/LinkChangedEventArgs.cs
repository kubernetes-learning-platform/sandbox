namespace KubernetesLearning.SandboxClient;

public sealed class LinkChangedEventArgs(SandboxLink link, uint reconnectAttempt, DateTimeOffset? lastStateAt) : EventArgs
{
    public SandboxLink Link { get; } = link;

    public uint ReconnectAttempt { get; } = reconnectAttempt;

    public DateTimeOffset? LastStateAt { get; } = lastStateAt;
}

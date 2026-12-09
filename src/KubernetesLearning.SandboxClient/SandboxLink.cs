namespace KubernetesLearning.SandboxClient;

/// <summary>The state of the link between api and a sandbox.</summary>
public enum SandboxLink
{
    /// <summary>Frames arrive and commands run.</summary>
    Live,

    /// <summary>The link dropped and is being redialled. The sandbox keeps running; commands fail with <c>UNAVAILABLE</c>.</summary>
    Reconnecting,
}

/// <summary>What <see cref="ISandboxSession.LinkChanged"/> reports, in the shape of <c>SessionStatus</c>.</summary>
public sealed class LinkChangedEventArgs(SandboxLink link, uint reconnectAttempt, DateTimeOffset? lastStateAt) : EventArgs
{
    /// <summary>The new state of the link.</summary>
    public SandboxLink Link { get; } = link;

    /// <summary>While reconnecting, the redial attempt, counting from 1. Zero when live.</summary>
    public uint ReconnectAttempt { get; } = reconnectAttempt;

    /// <summary>When the last frame arrived on <see cref="ISandboxSession.State"/>, or null if none has.</summary>
    public DateTimeOffset? LastStateAt { get; } = lastStateAt;
}

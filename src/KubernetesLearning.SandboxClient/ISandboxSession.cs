using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient;

/// <summary>
/// One sandbox as api sees it: what its harness pushes, the commands api runs in it, and the state of the link
/// to it. Open one with <see cref="ISandboxSessionFactory"/> and dispose it when the session ends.
/// </summary>
public interface ISandboxSession : IAsyncDisposable
{
    /// <summary>The sandbox this session is attached to.</summary>
    string SandboxId { get; }

    /// <summary>
    /// What the harness pushes, in order: frames whose body is a <see cref="TopologySnapshot"/>,
    /// <see cref="TopologyDiff"/>, <see cref="ClusterEvent"/> or <see cref="ClusterStatus"/>. A snapshot comes
    /// first, again after <see cref="RequestSnapshotAsync"/>, and again when the link comes back. Frames are kept
    /// from the moment the session opens until they are read. It has one reader, and it ends when the session is
    /// disposed.
    /// </summary>
    IAsyncEnumerable<HarnessFrame> State { get; }

    /// <summary>Whether the link to the sandbox is up.</summary>
    SandboxLink Link { get; }

    /// <summary>Raised when <see cref="Link"/> changes, on the thread that noticed the change.</summary>
    event EventHandler<LinkChangedEventArgs>? LinkChanged;

    /// <summary>
    /// Runs a command on the workstation or on a node and waits for it to finish. A failure the sandbox reports,
    /// such as an unknown node, a timeout or a link that is reconnecting, comes back as the error in
    /// <see cref="ExecResult.Exit"/>, not as an exception.
    /// </summary>
    Task<ExecResult> ExecAsync(Target target, IReadOnlyList<string> argv, Actor actor, CancellationToken cancellationToken = default);

    /// <summary>Asks for a fresh <see cref="TopologySnapshot"/>, such as after a gap in the diffs. It arrives on <see cref="State"/>.</summary>
    Task RequestSnapshotAsync(CancellationToken cancellationToken = default);
}

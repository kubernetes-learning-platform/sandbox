namespace KubernetesLearning.EnvManager.Relay;

public sealed class ApiAttachment(Task previousStopped, bool reattach) : IDisposable
{
    private readonly CancellationTokenSource replaced = new();
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task PreviousStopped { get; } = previousStopped;

    public bool Reattach { get; } = reattach;

    public CancellationToken Replaced => replaced.Token;

    public Task Stopped => stopped.Task;

    public void Replace() => replaced.Cancel();

    public void MarkStopped() => stopped.TrySetResult();

    public void Dispose() => replaced.Dispose();
}

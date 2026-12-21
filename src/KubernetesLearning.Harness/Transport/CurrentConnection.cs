using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Transport;

public sealed class CurrentConnection
{
    private readonly Lock gate = new();
    private TaskCompletionSource<HarnessConnection> attached = NewSlot();

    public void Attach(HarnessConnection connection)
    {
        lock (gate)
        {
            if (attached.Task.IsCompleted)
            {
                attached = NewSlot();
            }

            attached.SetResult(connection);
        }
    }

    public async Task SendAsync(HarnessFrame frame, CancellationToken cancellationToken)
    {
        while (true)
        {
            var slot = Slot();
            var connection = await slot.Task.WaitAsync(cancellationToken);
            if (await connection.SendAsync(frame, cancellationToken))
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            Forget(slot);
        }
    }

    private TaskCompletionSource<HarnessConnection> Slot()
    {
        lock (gate)
        {
            return attached;
        }
    }

    private void Forget(TaskCompletionSource<HarnessConnection> slot)
    {
        lock (gate)
        {
            if (attached == slot)
            {
                attached = NewSlot();
            }
        }
    }

    private static TaskCompletionSource<HarnessConnection> NewSlot() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

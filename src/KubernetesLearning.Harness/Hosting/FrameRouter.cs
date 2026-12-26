using System.Collections.Concurrent;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Harness.Handlers;
using KubernetesLearning.Harness.Topology;
using KubernetesLearning.Harness.Transport;
using KubernetesLearning.Shared;
using KubernetesLearning.V1;

namespace KubernetesLearning.Harness.Hosting;

public sealed class FrameRouter(ExecHandler exec, PtyHandler terminals, StatePublisher state)
{
    private readonly ConcurrentDictionary<Task, byte> running = new();

    public async Task RouteAsync(HarnessFrame frame, HarnessConnection connection)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(connection);
        switch (frame.BodyCase)
        {
            case HarnessFrame.BodyOneofCase.Exec:
                Track(Task.Run(() => exec.RunAsync(frame.Exec, connection)), $"exec {frame.Exec.RequestId}");
                break;
            case HarnessFrame.BodyOneofCase.SnapshotRequest:
                state.RequestSnapshot(connection);
                break;
            case HarnessFrame.BodyOneofCase.PtyOpen:
                await terminals.OpenAsync(frame.PtyOpen, connection);
                break;
            case HarnessFrame.BodyOneofCase.PtyInput:
                await terminals.WriteAsync(frame.PtyInput, connection);
                break;
            case HarnessFrame.BodyOneofCase.PtyResize:
                await terminals.ResizeAsync(frame.PtyResize, connection);
                break;
            case HarnessFrame.BodyOneofCase.PtyClose:
                await terminals.CloseAsync(frame.PtyClose, connection);
                break;
            default:
                Log.Info($"ignoring {frame.BodyCase} from envmgr: not supported yet");
                break;
        }
    }

    public async Task WaitForHandlersAsync(TimeSpan limit)
    {
        if (await Attempt.RunAsync<TimeoutException>(() => Task.WhenAll(running.Keys).WaitAsync(limit)) is not null)
        {
            Log.Warn($"{running.Count} handlers still running after {limit.TotalSeconds:0} s");
        }
    }

    private void Track(Task work, string name)
    {
        var observed = ObserveAsync(work, name);
        running.TryAdd(observed, 0);
        _ = observed.ContinueWith(done => running.TryRemove(done, out _), TaskScheduler.Default);
    }

    private static async Task ObserveAsync(Task work, string name)
    {
        if (await Attempt.RunAsync<Exception>(() => work) is { } failure)
        {
            Log.Error($"{name} failed: {failure}");
        }
    }
}

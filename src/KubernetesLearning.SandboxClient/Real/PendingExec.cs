using System.Buffers;
using Google.Protobuf;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Real;

internal sealed class PendingExec(string requestId)
{
    private readonly Lock gate = new();
    private readonly ArrayBufferWriter<byte> stdout = new();
    private readonly ArrayBufferWriter<byte> stderr = new();
    private readonly TaskCompletionSource<ExecResult> done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string RequestId { get; } = requestId;

    public Task<ExecResult> Result => done.Task;

    public void Append(ExecOutput output)
    {
        lock (gate)
        {
            (output.Stream == OutputStream.Stderr ? stderr : stdout).Write(output.Data.Span);
        }
    }

    public void Complete(ExecExit exit)
    {
        lock (gate)
        {
            done.TrySetResult(new ExecResult(ByteString.CopyFrom(stdout.WrittenSpan), ByteString.CopyFrom(stderr.WrittenSpan), exit));
        }
    }

    public void Fail(Error error) => Complete(new ExecExit { RequestId = RequestId, Error = error.Clone() });
}

using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Relay;

public static class FrameDirections
{
    public static bool IsForHarness(HarnessFrame.BodyOneofCase body) => body is
        HarnessFrame.BodyOneofCase.SnapshotRequest
        or HarnessFrame.BodyOneofCase.Exec
        or HarnessFrame.BodyOneofCase.PtyOpen
        or HarnessFrame.BodyOneofCase.PtyInput
        or HarnessFrame.BodyOneofCase.PtyResize
        or HarnessFrame.BodyOneofCase.PtyClose
        or HarnessFrame.BodyOneofCase.FileWrite
        or HarnessFrame.BodyOneofCase.FileRead
        or HarnessFrame.BodyOneofCase.ManifestRead
        or HarnessFrame.BodyOneofCase.Apply
        or HarnessFrame.BodyOneofCase.Fault
        or HarnessFrame.BodyOneofCase.RevertFault
        or HarnessFrame.BodyOneofCase.Check;

    public static bool IsFromHarness(HarnessFrame.BodyOneofCase body) => body is
        HarnessFrame.BodyOneofCase.ClusterStatus
        or HarnessFrame.BodyOneofCase.ExecOutput
        or HarnessFrame.BodyOneofCase.ExecExit
        or HarnessFrame.BodyOneofCase.PtyOutput
        or HarnessFrame.BodyOneofCase.PtyClosed
        or HarnessFrame.BodyOneofCase.FileResult
        or HarnessFrame.BodyOneofCase.ManifestResult
        or HarnessFrame.BodyOneofCase.ApplyResult
        or HarnessFrame.BodyOneofCase.FaultResult
        or HarnessFrame.BodyOneofCase.RevertFaultResult
        or HarnessFrame.BodyOneofCase.CheckResults
        or HarnessFrame.BodyOneofCase.Snapshot
        or HarnessFrame.BodyOneofCase.Diff
        or HarnessFrame.BodyOneofCase.ClusterEvent;
}

using System.Runtime.InteropServices;

namespace KubernetesLearning.Harness.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct PollRequest
{
    public int File;
    public short Wanted;
    public short Happened;
}

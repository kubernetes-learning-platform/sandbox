using System.Runtime.InteropServices;

namespace KubernetesLearning.Harness.Native;

[StructLayout(LayoutKind.Sequential)]
internal readonly struct WindowSize(ushort rows, ushort cols)
{
    public readonly ushort Rows = rows;
    public readonly ushort Cols = cols;
    public readonly ushort WidthPixels;
    public readonly ushort HeightPixels;
}

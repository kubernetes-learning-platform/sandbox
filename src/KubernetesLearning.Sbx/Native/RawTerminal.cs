using System.Runtime.InteropServices;

namespace KubernetesLearning.Sbx.Native;

public sealed unsafe partial class RawTerminal : IDisposable
{
    private const int OpaqueSize = 512;
    private const int Input = 0;
    private const int Now = 0;

    private readonly byte[] saved = new byte[OpaqueSize];
    private readonly bool changed;

    public RawTerminal()
    {
        fixed (byte* before = saved)
        {
            if (Console.IsInputRedirected || GetAttributes(Input, before) != 0)
            {
                return;
            }

            var raw = stackalloc byte[OpaqueSize];
            saved.CopyTo(new Span<byte>(raw, OpaqueSize));
            MakeRaw(raw);
            changed = SetAttributes(Input, Now, raw) == 0;
        }
    }

    public void Dispose()
    {
        if (!changed)
        {
            return;
        }

        fixed (byte* before = saved)
        {
            _ = SetAttributes(Input, Now, before);
        }
    }

    [LibraryImport("libc", EntryPoint = "tcgetattr")]
    private static partial int GetAttributes(int file, byte* attributes);

    [LibraryImport("libc", EntryPoint = "tcsetattr")]
    private static partial int SetAttributes(int file, int when, byte* attributes);

    [LibraryImport("libc", EntryPoint = "cfmakeraw")]
    private static partial void MakeRaw(byte* attributes);
}

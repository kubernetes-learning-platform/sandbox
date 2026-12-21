using System.ComponentModel;
using System.Runtime.InteropServices;
using KubernetesLearning.Harness.Native;
using Microsoft.Win32.SafeHandles;

namespace KubernetesLearning.Harness.Terminals;

public sealed unsafe class PtyProcess : IDisposable
{
    private const int NameSize = 128;

    private readonly SafeFileHandle master;
    private readonly int pid;
    private int? exitCode;

    private PtyProcess(SafeFileHandle master, int pid)
    {
        this.master = master;
        this.pid = pid;
    }

    public static PtyProcess Start(string program, IReadOnlyList<string> argv, IReadOnlyList<string> environment, ushort cols, ushort rows)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("the terminal needs Linux");
        }

        var master = new SafeFileHandle(
            Check(LibC.OpenTerminal(LibC.ReadWrite | LibC.NoControllingTerminal | LibC.NonBlocking | LibC.CloseOnExec)), ownsHandle: true);
        try
        {
            Check(LibC.GrantTerminal(master));
            Check(LibC.UnlockTerminal(master));
            var name = stackalloc byte[NameSize];
            CheckError(LibC.TerminalName(master, name, NameSize));
            Check(LibC.Control(master, LibC.SetWindowSize, new WindowSize(rows, cols)));
            return new PtyProcess(master, Spawn(program, argv, environment, name));
        }
        catch
        {
            master.Dispose();
            throw;
        }
    }

    public int Read(Span<byte> buffer, TimeSpan limit)
    {
        var request = new PollRequest { File = (int)master.DangerousGetHandle(), Wanted = LibC.PollIn };
        if (LibC.Poll(ref request, 1, (int)limit.TotalMilliseconds) <= 0)
        {
            return 0;
        }

        var total = 0;
        fixed (byte* start = buffer)
        {
            while (total < buffer.Length)
            {
                var read = LibC.Read(master, start + total, (nuint)(buffer.Length - total));
                if (read > 0)
                {
                    total += (int)read;
                    continue;
                }

                var waiting = read < 0 && Marshal.GetLastPInvokeError() is LibC.TryAgain or LibC.Interrupted;
                return total > 0 || waiting ? total : -1;
            }
        }

        return total;
    }

    public int Write(ReadOnlySpan<byte> data)
    {
        fixed (byte* start = data)
        {
            var written = LibC.Write(master, start, (nuint)data.Length);
            return written >= 0 ? (int)written : Marshal.GetLastPInvokeError() is LibC.TryAgain or LibC.Interrupted ? 0 : -1;
        }
    }

    public void Resize(ushort cols, ushort rows) => Check(LibC.Control(master, LibC.SetWindowSize, new WindowSize(rows, cols)));

    public int? ExitCode()
    {
        if (exitCode is null && LibC.WaitForChild(pid, out var status, LibC.NoHang) != 0)
        {
            var signal = status & 0x7f;
            exitCode = signal == 0 ? (status >> 8) & 0xff : 128 + signal;
        }

        return exitCode;
    }

    public void Dispose() => master.Dispose();

    private static int Spawn(string program, IReadOnlyList<string> argv, IReadOnlyList<string> environment, byte* terminal)
    {
        var attributes = stackalloc byte[LibC.OpaqueSize];
        var actions = stackalloc byte[LibC.OpaqueSize];
        var signals = stackalloc byte[LibC.OpaqueSize];
        using var arguments = new NativeStrings(argv);
        using var variables = new NativeStrings(environment);
        CheckError(LibC.InitAttributes(attributes));
        CheckError(LibC.InitActions(actions));
        try
        {
            Check(LibC.FillSignals(signals));
            CheckError(LibC.SetSignalDefaults(attributes, signals));
            Check(LibC.EmptySignals(signals));
            CheckError(LibC.SetSignalMask(attributes, signals));
            CheckError(LibC.SetFlags(
                attributes, LibC.SpawnNewSession | LibC.SpawnSetSignalDefaults | LibC.SpawnSetSignalMask));
            CheckError(LibC.AddOpen(actions, 0, terminal, LibC.ReadWrite, 0));
            CheckError(LibC.AddDuplicate(actions, 0, 1));
            CheckError(LibC.AddDuplicate(actions, 0, 2));
            CheckError(LibC.Spawn(out var pid, program, actions, attributes, arguments.Pointer, variables.Pointer));
            return pid;
        }
        finally
        {
            _ = LibC.DestroyActions(actions);
            _ = LibC.DestroyAttributes(attributes);
        }
    }

    private static int Check(int result) => result >= 0 ? result : throw new Win32Exception(Marshal.GetLastPInvokeError());

    private static void CheckError(int error)
    {
        if (error != 0)
        {
            throw new Win32Exception(error);
        }
    }
}

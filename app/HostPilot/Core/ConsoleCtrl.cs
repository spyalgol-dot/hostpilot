using System.Runtime.InteropServices;

namespace HostPilot.Core;

/// <summary>
/// Presses Ctrl+C in a game server's hidden console: how Valheim, Palworld, Satisfactory and Enshrouded save and
/// shut down cleanly (closing them kills them mid-save). HostPilot has no console of its own, so it briefly joins
/// the server's console, sends the key, and leaves.
/// </summary>
public static class ConsoleCtrl
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint group);

    [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WriteConsoleInputW(Microsoft.Win32.SafeHandles.SafeFileHandle console, [In] Key[] keys, uint count, out uint written);

    /// <summary>Windows' INPUT_RECORD holding a KEY_EVENT_RECORD.</summary>
    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 20)]
    struct Key
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int Down;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort Code;
        [FieldOffset(12)] public ushort Scan;
        [FieldOffset(14)] public ushort Char;
        [FieldOffset(16)] public uint Shift;
    }

    /// <summary>
    /// Held while HostPilot ignores Ctrl+C for itself: a server started in that moment would inherit "ignore Ctrl+C"
    /// and could never be stopped cleanly, so starting a game server takes this lock too.
    /// </summary>
    public static readonly object Gate = new();

    /// <summary>True if the key was sent (the server then has its own time to save and exit).</summary>
    public static bool SendCtrlC(int pid)
    {
        if (!OperatingSystem.IsWindows()) return kill(pid, 15 /* SIGTERM: "please save and stop" */) == 0;
        lock (Gate)
        {
            FreeConsole(); // in case anything left HostPilot attached somewhere
            if (!AttachConsole((uint)pid)) return false;
            // Ignore it ourselves: the key goes to every program on that console, HostPilot included now.
            SetConsoleCtrlHandler(IntPtr.Zero, true);
            try
            {
                return GenerateConsoleCtrlEvent(0 /* CTRL_C_EVENT */, 0);
            }
            finally
            {
                FreeConsole();
                Thread.Sleep(300); // the event arrives asynchronously: stay deaf to it a moment longer
                SetConsoleCtrlHandler(IntPtr.Zero, false);
            }
        }
    }

    /// <summary>Types a line and Enter into the server's hidden console, for games that read commands nowhere else. True if it got there.</summary>
    public static bool Type(int pid, string line)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var keys = new List<Key>();
        foreach (var c in line + "\r")
            foreach (var down in new[] { 1, 0 })
                keys.Add(new Key { Type = 1 /* KEY_EVENT */, Down = down, Repeat = 1, Code = (ushort)(c == '\r' ? 13 : 0), Char = c });
        lock (Gate)
        {
            FreeConsole();
            if (!AttachConsole((uint)pid)) return false;
            try
            {
                using var input = CreateFileW("CONIN$", 0xC0000000 /* read and write */, 3, IntPtr.Zero, 3 /* it exists */, 0, IntPtr.Zero);
                return !input.IsInvalid && WriteConsoleInputW(input, [.. keys], (uint)keys.Count, out var written) && written == keys.Count;
            }
            finally { FreeConsole(); }
        }
    }
}

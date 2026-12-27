using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HostPilot.Core;

/// <summary>
/// Servers started through cmd.exe: finds the program doing the work under it, so the panel shows the game's memory
/// and processor use instead of cmd's.
/// </summary>
public static class ProcessTree
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public uint Size, Usage, Pid;
        public UIntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    /// <summary>The biggest program below this one, or null when it runs alone.</summary>
    public static Process? Biggest(int pid)
    {
        Process? best = null;
        foreach (var id in Under(pid, Parents()))
        {
            Process p;
            try { p = Process.GetProcessById(id); }
            catch (ArgumentException) { continue; } // it just ended
            try
            {
                if (best == null || p.WorkingSet64 > best.WorkingSet64) (best, p) = (p, best!);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            p?.Dispose();
        }
        return best;
    }

    internal static List<int> Under(int pid, IReadOnlyList<(int Pid, int Parent)> all)
    {
        var found = new List<int>();
        for (var next = new Queue<int>([pid]); next.TryDequeue(out var at);)
            foreach (var (id, parent) in all)
                if (parent == at && id != pid && !found.Contains(id))
                {
                    found.Add(id);
                    next.Enqueue(id);
                }
        return found;
    }

    static List<(int, int)> Parents()
    {
        var all = new List<(int, int)>();
        if (!OperatingSystem.IsWindows()) return all;
        var snapshot = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (snapshot == new IntPtr(-1)) return all;
        try
        {
            var e = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
            for (var more = Process32FirstW(snapshot, ref e); more; more = Process32NextW(snapshot, ref e)) all.Add(((int)e.Pid, (int)e.Parent));
        }
        finally { CloseHandle(snapshot); }
        return all;
    }
}

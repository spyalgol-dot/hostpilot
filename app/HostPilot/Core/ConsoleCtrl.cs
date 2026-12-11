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

    /// <summary>
    /// Held while HostPilot ignores Ctrl+C for itself: a server started in that moment would inherit "ignore Ctrl+C"
    /// and could never be stopped cleanly, so starting a game server takes this lock too.
    /// </summary>
    public static readonly object Gate = new();

    /// <summary>True if the key was sent (the server then has its own time to save and exit).</summary>
    public static bool SendCtrlC(int pid)
    {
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
}

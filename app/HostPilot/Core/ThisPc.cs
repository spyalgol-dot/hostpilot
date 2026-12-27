using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HostPilot.Core;

/// <summary>What HostPilot asks of Windows: opening when you sign in, and not falling asleep while friends play.</summary>
public static class ThisPc
{
    /// <summary>How HostPilot is started with Windows: only the tray icon, no window.</summary>
    public const string TrayArg = "--tray";

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string Name = "HostPilot";

    static string Command => $"\"{Environment.ProcessPath}\" {TrayArg}";

    /// <summary>Adds or removes HostPilot in this Windows user's own startup list (no admin, visible in Task Manager).</summary>
    public static void OpenWithWindows(bool on)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) run.SetValue(Name, Command);
        else run.DeleteValue(Name, throwOnMissingValue: false);
    }

    /// <summary>True when the user switched HostPilot off in Task Manager's startup list, which wins over ours.</summary>
    public static bool BlockedByWindows()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return Disabled(approved?.GetValue(Name) as byte[]);
    }

    /// <summary>Windows keeps a small binary value per startup app; an odd first byte means switched off.</summary>
    internal static bool Disabled(byte[]? value) => value is { Length: > 0 } && (value[0] & 1) == 1;

    /// <summary>Whether the PC should stay awake now. Games without a player count only do so with "on".</summary>
    public static bool ShouldStayAwake(string mode, IEnumerable<ServerInstance> servers) => mode switch
    {
        "players" => servers.Any(s => s.IsRunning && s.Players.Count > 0),
        "on" => servers.Any(s => s.IsRunning || s.Asleep), // a sleeping server still answers whoever joins
        _ => false,
    };

    /// <summary>
    /// Restarts Windows' own "nobody is using this PC" clock. Asked again every 30 seconds, so nothing has to be undone:
    /// when HostPilot stops asking (or quits), the PC sleeps as usual. The screen may still turn off, and the lid, the
    /// power button and Start → Sleep still work.
    /// </summary>
    public static void StayAwake()
    {
        if (OperatingSystem.IsWindows()) SetThreadExecutionState(SystemRequired);
    }

    const uint SystemRequired = 0x00000001;
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
}

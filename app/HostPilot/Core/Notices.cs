using System.Collections.Concurrent;

namespace HostPilot.Core;

/// <summary>
/// Things someone should know while HostPilot is only an icon by the clock: a crash, a disk that is nearly full, a
/// backup that didn't work. Each kind is told once, and again only after a while if it is still so.
/// </summary>
public static class Notices
{
    /// <summary>How a notice reaches the screen (title, text). The app sets it; without one nothing is shown.</summary>
    public static Action<string, string>? Show { get; set; }

    static readonly ConcurrentDictionary<string, DateTime> Told = new();

    /// <summary>Tells about one problem; the same key stays quiet for as long as <paramref name="quiet"/>.</summary>
    /// <returns>Whether it was told now.</returns>
    public static bool Tell(string key, string title, string text, TimeSpan quiet, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        if (Told.TryGetValue(key, out var last) && now - last < quiet) return false;
        Told[key] = now;
        if (AppSettings.Now.Notify) Show?.Invoke(title, text);
        if (AppSettings.Now.AlertHook is { Length: > 0 } hook) _ = Send(hook, $"⚠️ **{Plain(title)}**\n{Plain(text)}");
        return true;
    }

    /// <summary>To the host's own Discord channel, and so to their phone. Tests listen here.</summary>
    internal static Func<string, string, Task> Send = (hook, text) => Upkeep.PostAsync(hook, "HostPilot", text);

    /// <summary>Names come from others: no formatting, no links that hide where they go.</summary>
    static string Plain(string s) => System.Text.RegularExpressions.Regex.Replace(s.Length > 500 ? s[..500] : s, @"([\\*_~`|>\[\]()#@<])", @"\$1");

    /// <summary>The problem is gone: if it comes back, that is news again.</summary>
    public static void Over(string key) => Told.TryRemove(key, out _);

    // ---------- crashes ----------

    public static void Crashed(ServerInstance s, bool restarts) => Tell($"crash:{s.Id}:{restarts}", $"{s.Config.Name} crashed",
        restarts ? "HostPilot is starting it again. Open HostPilot to see what happened."
        : s.Config.AutoRestart ? "It crashed several times in a row, so HostPilot left it off. Open HostPilot to see why."
        : "It stays off until you start it. Open HostPilot to see what happened.", TimeSpan.FromMinutes(10));

    // ---------- backups ----------

    /// <summary>A backup nobody was watching (automatic or scheduled) failed. Also told in the server's Discord channel.</summary>
    public static void BackupFailed(ServerInstance s, string why)
    {
        if (Tell($"backup:{s.Id}", $"{s.Config.Name} wasn't backed up", why, TimeSpan.FromHours(12)))
            _ = Upkeep.DiscordAsync(s, $"⚠️ The automatic backup failed: {why}");
    }

    public static void CopyFailed(ServerInstance s, string why) => Tell($"copy:{s.Id}", $"{s.Config.Name}: no second backup copy",
        $"The backup on this PC is fine. {why}", TimeSpan.FromHours(24));

    // ---------- disks ----------

    /// <summary>Below this, a world that saves or a backup can fail any moment.</summary>
    public const long Low = 2L << 30;

    /// <summary>Checked every minute for each drive that holds servers or backups.</summary>
    public static void CheckDisks(IEnumerable<string> folders)
    {
        foreach (var drive in folders.Select(Files.DriveOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { CheckDisk(drive, new DriveInfo(drive).AvailableFreeSpace); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { } // unplugged, or a network folder
        }
    }

    internal static bool CheckDisk(string drive, long free, DateTime? at = null)
    {
        if (free < Low)
            return Tell($"disk:{drive}", $"Drive {drive.TrimEnd('\\')} is nearly full",
                $"Only {free / 1e9:0.0} GB is left. Worlds and backups stop saving when it's full: free some space, or keep fewer backups.", TimeSpan.FromHours(24), at);
        if (free > Low + (1L << 30)) Over($"disk:{drive}"); // a bit more than the limit, or it would flicker
        return false;
    }
}

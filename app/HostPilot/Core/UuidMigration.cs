using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Turning "Let TLauncher players in" on or off changes every player's ID (offline IDs come from the name,
/// online ones from Mojang), so their items would seem to vanish. This renames their save files to the new IDs.
/// </summary>
public static class UuidMigration
{
    /// <summary>The ID an offline-mode server gives a name: a v3 UUID of "OfflinePlayer:&lt;name&gt;".</summary>
    public static string OfflineUuid(string name)
    {
        var h = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        h[6] = (byte)((h[6] & 0x0f) | 0x30);
        h[8] = (byte)((h[8] & 0x3f) | 0x80);
        var hex = Convert.ToHexString(h).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    /// <summary>Mojang's ID for a name, or null for a name without a Minecraft account. Throws when Mojang doesn't answer. Swappable for tests.</summary>
    internal static Func<string, Task<string?>> OnlineLookup = OnlineUuidAsync;

    static async Task<string?> OnlineUuidAsync(string name)
    {
        try
        {
            var r = await Http.GetJsonAsync<JsonObject>($"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(name)}");
            var id = (string?)r?["id"];
            return id is { Length: 32 } ? $"{id[..8]}-{id[8..12]}-{id[12..16]}-{id[16..20]}-{id[20..]}" : null;
        }
        catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest) { return null; } // not a premium name
    }

    public static async Task<string> RunAsync(ServerInstance s, bool toOffline, IProgress<string> log)
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        var world = s.WorldDir;
        string[] dirs =
        [
            Path.Combine(world, "players", "data"), Path.Combine(world, "players", "stats"), Path.Combine(world, "players", "advancements"),
            Path.Combine(world, "playerdata"), Path.Combine(world, "stats"), Path.Combine(world, "advancements"),
        ];
        string[] lists = ["ops.json", "whitelist.json", "banned-players.json", "usercache.json"];

        log.Report("Backing up player files…");
        var backup = Path.Combine(Paths.Backups, s.Id, $"before-id-change-{DateTime.Now:yyyyMMdd-HHmmss-fff}.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        using (var zip = ZipFile.Open(backup, ZipArchiveMode.Create))
        {
            foreach (var d in dirs.Where(Directory.Exists))
            foreach (var f in Directory.GetFiles(d))
                zip.CreateEntryFromFile(f, Path.GetRelativePath(s.Dir, f));
            foreach (var l in lists.Select(l => Path.Combine(s.Dir, l)).Where(File.Exists))
                zip.CreateEntryFromFile(l, Path.GetFileName(l));
        }

        // Every ID a name may have played under, mapped to the one it gets now. Both sides are worked out from the
        // name (offline IDs from the name itself, online ones from Mojang) as well as usercache.json, because after a
        // half-finished switch usercache only lists one side.
        var cacheFile = Path.Combine(s.Dir, "usercache.json");
        var cacheText = File.Exists(cacheFile) ? File.ReadAllText(cacheFile) : "";
        var cache = string.IsNullOrWhiteSpace(cacheText) ? new JsonArray()
            : Json.ParseOrNull(cacheText) as JsonArray
              ?? throw new InvalidOperationException("usercache.json isn't valid JSON, so player IDs can't be matched. Start and stop the server once to rebuild it, then try again.");
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in cache.Where(e => e?["name"] != null && e["uuid"] != null).GroupBy(e => (string)e!["name"]!, StringComparer.OrdinalIgnoreCase))
        {
            var name = group.Key;
            string? online = null;
            try { online = await OnlineLookup(name); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                // Going on would leave this player behind with an empty inventory. Nothing has moved yet.
                // To offline IDs it isn't needed when the server's own list already has the old ID.
                if (!toOffline || group.All(x => string.Equals((string?)x!["uuid"], OfflineUuid(name), StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Mojang didn't answer when HostPilot asked for {name}'s player ID, so nothing was changed. Try again in a few minutes.", e);
            }
            var next = toOffline ? OfflineUuid(name) : online;
            if (next == null)
            {
                log.Report($"{name}: no Mojang account with that name, left as is.");
                continue;
            }
            IEnumerable<string?> olds = [.. group.Select(e => (string?)e!["uuid"]), toOffline ? online : OfflineUuid(name)];
            foreach (var old in olds.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                if (!string.Equals(old, next, StringComparison.OrdinalIgnoreCase)) map[old] = next;
        }

        var moved = 0;
        foreach (var (old, next) in map)
        foreach (var d in dirs.Where(Directory.Exists))
        foreach (var ext in new[] { ".dat", ".dat_old", ".json" })
        {
            var from = Path.Combine(d, old + ext);
            var to = Path.Combine(d, next + ext);
            if (!File.Exists(from)) continue;
            // Both exist when the world ran under the other mode once before (2026-10-30: four players got their
            // days-old TLauncher files back instead of their main progress). The newer one is the one in use;
            // the older stays in the backup above.
            if (File.Exists(to) && File.GetLastWriteTimeUtc(to) >= File.GetLastWriteTimeUtc(from))
            {
                log.Report($"Kept {Path.GetFileName(to)}: it's newer than {Path.GetFileName(from)}.");
                continue;
            }
            Files.MoveOver(from, to);
            moved++;
        }
        foreach (var l in lists.Select(l => Path.Combine(s.Dir, l)).Where(File.Exists))
        {
            var text = File.ReadAllText(l);
            foreach (var (old, next) in map) text = text.Replace(old, next, StringComparison.OrdinalIgnoreCase);
            // Two old IDs can land on the same new one (an op listed under both): keep one entry per ID.
            if (Json.ParseOrNull(text) is JsonArray entries)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in entries.ToList())
                    if ((string?)e?["uuid"] is { } id && !seen.Add(id)) entries.Remove(e);
                text = entries.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            }
            Files.WriteAtomic(l, text);
        }
        var summary = $"Moved {moved} files for {map.Count} players. Backup: {backup}";
        log.Report(summary);
        return summary;
    }
}

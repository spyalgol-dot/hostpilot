using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Turning "Allow TLauncher players" on or off changes every player's ID (offline IDs come from the name,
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

    static async Task<string?> OnlineUuidAsync(string name)
    {
        try
        {
            var r = await Http.GetJsonAsync<JsonObject>($"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(name)}");
            var id = (string?)r?["id"];
            return id is { Length: 32 } ? $"{id[..8]}-{id[8..12]}-{id[12..16]}-{id[16..20]}-{id[20..]}" : null;
        }
        catch (HttpRequestException) { return null; } // 404: not a premium name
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
        var backup = Path.Combine(Paths.Backups, s.Id, $"before-id-change-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        using (var zip = ZipFile.Open(backup, ZipArchiveMode.Create))
        {
            foreach (var d in dirs.Where(Directory.Exists))
            foreach (var f in Directory.GetFiles(d))
                zip.CreateEntryFromFile(f, Path.GetRelativePath(s.Dir, f));
            foreach (var l in lists.Select(l => Path.Combine(s.Dir, l)).Where(File.Exists))
                zip.CreateEntryFromFile(l, Path.GetFileName(l));
        }

        var cache = JsonNode.Parse(File.Exists(Path.Combine(s.Dir, "usercache.json")) ? File.ReadAllText(Path.Combine(s.Dir, "usercache.json")) : "[]")!.AsArray();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in cache)
        {
            var name = (string?)e?["name"];
            var old = (string?)e?["uuid"];
            if (name == null || old == null) continue;
            var next = toOffline ? OfflineUuid(name) : await OnlineUuidAsync(name);
            if (next == null)
            {
                log.Report($"{name}: no Mojang account with that name, left as is.");
                continue;
            }
            if (!string.Equals(next, old, StringComparison.OrdinalIgnoreCase)) map[old] = next;
        }

        var moved = 0;
        foreach (var (old, next) in map)
        foreach (var d in dirs.Where(Directory.Exists))
        foreach (var ext in new[] { ".dat", ".dat_old", ".json" })
        {
            var from = Path.Combine(d, old + ext);
            var to = Path.Combine(d, next + ext);
            if (!File.Exists(from)) continue;
            if (File.Exists(to))
            {
                log.Report($"Kept {Path.GetFileName(to)}: a file for the new ID already exists.");
                continue;
            }
            File.Move(from, to);
            moved++;
        }
        foreach (var l in lists.Select(l => Path.Combine(s.Dir, l)).Where(File.Exists))
        {
            var text = File.ReadAllText(l);
            foreach (var (old, next) in map) text = text.Replace(old, next, StringComparison.OrdinalIgnoreCase);
            Files.WriteAtomic(l, text);
        }
        var summary = $"Moved {moved} files for {map.Count} players. Backup: {backup}";
        log.Report(summary);
        return summary;
    }
}

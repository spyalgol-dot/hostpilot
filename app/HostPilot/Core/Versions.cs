using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>Minecraft versions from Mojang's launcher metadata, Fabric versions from meta.fabricmc.net.</summary>
public static class Versions
{
    const string Manifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    const string FabricMeta = "https://meta.fabricmc.net/v2";

    static JsonNode? _manifest;
    static DateTime _manifestAt;

    static async Task<JsonNode> ManifestAsync(CancellationToken ct)
    {
        if (_manifest == null || DateTime.UtcNow - _manifestAt > TimeSpan.FromHours(1))
        {
            try
            {
                _manifest = await Http.GetJsonAsync<JsonNode>(Manifest, ct) ?? throw new InvalidOperationException("Empty version list.");
                _manifestAt = DateTime.UtcNow;
            }
            catch (Exception e) when (_manifest != null && !ct.IsCancellationRequested && e is HttpRequestException or InvalidOperationException or TaskCanceledException) { /* an hour-old list is better than none */ }
        }
        return _manifest;
    }

    static HashSet<string>? _fabric;
    static DateTime _fabricAt;

    /// <summary>Release versions that Fabric supports, newest first. Kept for an hour like the manifest, so the
    /// create dialog doesn't wait on two downloads every time it opens.</summary>
    public static async Task<List<string>> FabricReleasesAsync(CancellationToken ct = default)
    {
        if (_fabric == null || DateTime.UtcNow - _fabricAt > TimeSpan.FromHours(1))
        {
            _fabric = (await Http.GetJsonAsync<JsonArray>($"{FabricMeta}/versions/game", ct)
                       ?? throw new InvalidOperationException("Fabric's version list came back empty. Try again."))
                .Where(v => (bool?)v?["stable"] == true && v!["version"] is not null)
                .Select(v => (string)v!["version"]!)
                .ToHashSet();
            _fabricAt = DateTime.UtcNow;
        }
        var fabric = _fabric;
        return (await ReleasesAsync(ct)).Where(fabric.Contains).ToList();
    }

    /// <summary>Every full release (no snapshots), newest first.</summary>
    public static async Task<List<string>> ReleasesAsync(CancellationToken ct = default) =>
        (await ManifestAsync(ct))["versions"]!.AsArray()
            .Where(v => v!["type"]!.GetValue<string>() == "release")
            .Select(v => v!["id"]!.GetValue<string>())
            .ToList();

    /// <summary>The version's own JSON (java version, jar downloads). Cached on disk: it never changes.</summary>
    public static async Task<JsonNode> VersionJsonAsync(string id, CancellationToken ct = default)
    {
        var cache = Path.Combine(Paths.Cache, "versions", id + ".json");
        // A cache left empty or cut short (HostPilot closed mid-write) is fetched again rather than trusted.
        if (File.Exists(cache))
            try { if (JsonNode.Parse(await File.ReadAllTextAsync(cache, ct)) is { } cached) return cached; }
            catch (System.Text.Json.JsonException) { }
        var entry = (await ManifestAsync(ct))["versions"]!.AsArray()
                        .FirstOrDefault(v => v!["id"]!.GetValue<string>() == id)
                    ?? throw new InvalidOperationException($"Unknown Minecraft version {id}.");
        var json = await Http.Client.GetStringAsync(entry["url"]!.GetValue<string>(), ct);
        // Checked before it's cached, so a bad download is never kept as the answer for this version.
        var node = Json.ParseOrNull(json) ?? throw new InvalidOperationException($"Mojang's details for {id} came back empty or damaged. Try again.");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        Files.WriteAtomic(cache, json);
        return node;
    }

    public static async Task<int> JavaMajorAsync(string id, CancellationToken ct = default)
    {
        try
        {
            return (await VersionJsonAsync(id, ct))["javaVersion"]?["majorVersion"]?.GetValue<int>() ?? 8;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return GuessJava(id); // offline: fall back to the known rules
        }
    }

    /// <summary>Same rules Mojang ships: 26.x→25, 1.20.5+→21, 1.18+→17, 1.17→16, older→8.</summary>
    public static int GuessJava(string id)
    {
        var parts = id.Split('.', '-').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        if (parts[0] >= 26) return 25;
        var (minor, patch) = (parts.ElementAtOrDefault(1), parts.ElementAtOrDefault(2));
        if (minor > 20 || (minor == 20 && patch >= 5)) return 21;
        if (minor >= 18) return 17;
        return minor == 17 ? 16 : 8;
    }

    public static async Task<(string url, string sha1)> ServerJarAsync(string id, CancellationToken ct = default)
    {
        var server = (await VersionJsonAsync(id, ct))["downloads"]?["server"]
                     ?? throw new InvalidOperationException($"Minecraft {id} has no server download.");
        return (server["url"]!.GetValue<string>(), server["sha1"]!.GetValue<string>());
    }

    public static async Task<(string loader, string installer)> FabricLatestAsync(CancellationToken ct = default)
    {
        static string Stable(JsonArray a) =>
            a.First(v => v!["stable"]!.GetValue<bool>())!["version"]!.GetValue<string>();
        var loader = Stable((await Http.GetJsonAsync<JsonArray>($"{FabricMeta}/versions/loader", ct))!);
        var installer = Stable((await Http.GetJsonAsync<JsonArray>($"{FabricMeta}/versions/installer", ct))!);
        return (loader, installer);
    }

    public static string FabricServerLauncherUrl(string mc, string loader, string installer) =>
        $"{FabricMeta}/versions/loader/{mc}/{loader}/{installer}/server/jar";
}

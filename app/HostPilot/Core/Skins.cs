using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Skins on servers that allow TLauncher players. Offline-mode player IDs don't belong to a Minecraft account,
/// so nobody's skin shows. The SkinRestorer mod (server-side) looks each name up when they join: on
/// TLauncher (through HostPilot's /skins/tlauncher/{name}, below) and on official Minecraft accounts.
/// Official skins come signed by Mojang; TLauncher pictures have to be signed through MineSkin, which needs a free key.
/// </summary>
public static class Skins
{
    const string Mod = "skinrestorer";

    public static async Task PrepareAsync(ServerInstance s, IProgress<string> log)
    {
        var mods = Path.Combine(s.Dir, "mods");
        var installed = Directory.Exists(mods) ? Directory.GetFiles(mods, $"{Mod}-*.jar") : [];
        var want = s.Config.Skins && s.Config.Loader == "fabric" && s.Props().Get("online-mode") == "false";
        if (!want)
        {
            // Turned off: take the mod out again rather than leave a surprise in the mods folder.
            if (!s.Config.Skins) foreach (var jar in installed) File.Delete(jar);
            return;
        }
        if (installed.Length == 0)
        {
            log.Report("Adding SkinRestorer so everyone's skin shows…");
            Directory.CreateDirectory(mods);
            await Modrinth.InstallLatestAsync(Mod, s.Config.McVersion, "fabric", mods);
        }
        var file = Path.Combine(s.Dir, "config", "skinrestorer", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Files.WriteAtomic(file, Configure(File.Exists(file) ? File.ReadAllText(file) : null, s.Config, LinkSetup.AppPort).ToJsonString(Json.Opts));
    }

    /// <summary>
    /// Changes only HostPilot's part of SkinRestorer's config.json and keeps everything else. A file the mod
    /// hasn't written yet gets format version 3 (SkinRestorer 2.11, the 26.3 build); missing sections use its defaults.
    /// </summary>
    public static JsonObject Configure(string? existing, ServerConfig c, int appPort)
    {
        var root = (existing != null ? JsonNode.Parse(existing) as JsonObject : null) ?? new JsonObject { ["version"] = 3 };
        var join = Obj(root, "join");
        join.TryAdd("refreshSkin", true);
        var auto = Obj(join, "autoFetch");
        auto["enabled"] = true;
        auto.TryAdd("overrideExisting", false);
        var tl = !string.IsNullOrWhiteSpace(c.MineskinKey); // TLauncher pictures can't be signed without a key
        auto["providers"] = new JsonArray((c.SkinsFirst == "official" || !tl ? new[] { "mojang", "tlauncher" } : ["tlauncher", "mojang"])
            .Where(p => tl || p != "tlauncher").Select(p => (JsonNode)p!).ToArray());

        var providers = Obj(root, "providers");
        var mineskin = Obj(providers, "mineskin");
        mineskin.TryAdd("enabled", true);
        mineskin.TryAdd("name", "web");
        mineskin.TryAdd("cache", new JsonObject { ["enabled"] = true, ["duration"] = 300 });
        mineskin.TryAdd("allowedDomains", new JsonArray());
        mineskin["apiKey"] = c.MineskinKey?.Trim() ?? "";
        mineskin["proxyUrlUpload"] = true; // our lookup URL is on localhost: the server must fetch and upload it itself

        var custom = providers["custom"] as JsonArray ?? [];
        foreach (var old in custom.Where(x => (string?)x?["name"] == "tlauncher").ToList()) custom.Remove(old);
        custom.Add(new JsonObject
        {
            ["name"] = "tlauncher",
            ["type"] = "username-url",
            ["enabled"] = true,
            ["cache"] = new JsonObject { ["enabled"] = true, ["duration"] = 300 },
            ["urlTemplate"] = $"http://127.0.0.1:{appPort}/skins/tlauncher/{{username}}",
        });
        providers["custom"] = custom;
        return root;
    }

    static JsonObject Obj(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject o) return o;
        var made = new JsonObject();
        parent[key] = made;
        return made;
    }

    static readonly System.Text.RegularExpressions.Regex ValidName = new("^[A-Za-z0-9_]{1,16}$");

    /// <summary>The PNG of a TLauncher player's skin, or null. TLauncher's lookup gives the exact file (its names are case-sensitive).</summary>
    public static async Task<byte[]?> TLauncherAsync(string name, CancellationToken ct)
    {
        if (!ValidName.IsMatch(name)) return null;
        var info = await Http.Client.GetStringAsync($"https://auth.tlauncher.org/skin/profile/texture/login/{name}", ct);
        var url = (string?)JsonNode.Parse(info)?["SKIN"]?["url"];
        if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var u) || !u.Host.EndsWith("tlauncher.org", StringComparison.OrdinalIgnoreCase))
            return null;
        using var res = await Http.Client.GetAsync(u, ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadAsByteArrayAsync(ct) : null;
    }
}

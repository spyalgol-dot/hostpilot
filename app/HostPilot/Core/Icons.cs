using System.IO.Compression;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Item pictures for the panel. The game's own textures come from the Minecraft client jar (downloaded once
/// per version from Mojang, the same file launchers use) and stay in the local cache.
/// Each item maps to a flat picture ({f}) or a block drawn as a cube ({t, s}).
/// </summary>
public static class Icons
{
    static readonly SemaphoreSlim Gate = new(1, 1);

    public static string Dir(string mc) => Path.Combine(Paths.Cache, "assets", mc);

    public static async Task<JsonObject> MapAsync(string mc, CancellationToken ct = default)
    {
        var map = Path.Combine(Dir(mc), "icons.json");
        // A damaged or empty icons.json is built again rather than failing every time.
        if (Json.ReadNode(map) is JsonObject ready) return ready;
        await Gate.WaitAsync(ct);
        try
        {
            if (Json.ReadNode(map) is JsonObject built) return built;
            await ExtractAsync(mc, ct);
            var icons = Build(Path.Combine(Dir(mc), "assets", "minecraft"));
            Files.WriteAtomic(map, icons.ToJsonString());
            return icons;
        }
        finally
        {
            Gate.Release();
        }
    }

    static async Task ExtractAsync(string mc, CancellationToken ct)
    {
        var jar = Path.Combine(Paths.Cache, $"client-{mc}.jar");
        var client = (await Versions.VersionJsonAsync(mc, ct))["downloads"]?["client"]
                     ?? throw new InvalidOperationException($"No client download for {mc}.");
        await Http.DownloadAsync((string)client["url"]!, jar, (string?)client["sha1"], null, ct);
        using (var zip = ZipFile.OpenRead(jar))
            foreach (var e in zip.Entries)
            {
                var keep = e.FullName.StartsWith("assets/minecraft/textures/item/") ||
                           e.FullName.StartsWith("assets/minecraft/textures/block/") ||
                           e.FullName.StartsWith("assets/minecraft/items/") ||
                           e.FullName.StartsWith("assets/minecraft/models/");
                if (!keep || e.FullName.EndsWith('/')) continue;
                var dest = Path.Combine(Dir(mc), e.FullName.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, true);
            }
        File.Delete(jar);
    }

    /// <summary>
    /// items/&lt;id&gt;.json → its model → the model's parent chain → textures.
    /// ponytail: heuristic (first plain model, top/side guesses); special renderers like chests and beds fall back to a letter tile.
    /// </summary>
    public static JsonObject Build(string assets)
    {
        var icons = new JsonObject();
        var items = Path.Combine(assets, "items");
        // Before 1.21.4 there is no items folder: each item has a model of its own name.
        var older = !Directory.Exists(items);
        if (older) items = Path.Combine(assets, "models", "item");
        if (!Directory.Exists(items)) return icons;
        // That folder also holds pieces (a half-drawn bow, the shapes tools are drawn from) that aren't items by themselves.
        var pieces = older ? Pieces(items) : [];
        foreach (var file in Directory.GetFiles(items, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (pieces.Contains(id)) continue;
            var model = older ? "item/" + id : FirstModel(Json.ReadNode(file)?["model"]);
            if (model == null) continue;
            var tex = Textures(assets, model);
            string? T(params string[] keys) => keys.Select(k => Resolve(tex, k)).FirstOrDefault(v => v != null);
            var flat = T("layer0");
            if (flat != null)
            {
                icons[id] = new JsonObject { ["f"] = flat };
                continue;
            }
            var top = T("top", "end", "up", "all", "texture", "particle");
            var side = T("side", "front", "north", "all", "texture", "particle");
            if (top != null && side != null) icons[id] = new JsonObject { ["t"] = top, ["s"] = side };
        }
        return icons;
    }

    static HashSet<string> Pieces(string folder)
    {
        var pieces = new HashSet<string> { "generated", "handheld", "handheld_rod", "air" };
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            if (Json.ReadNode(file) is not JsonObject json) continue;
            var others = (json["overrides"] as JsonArray ?? []).Select(o => (string?)o?["model"]).Append((string?)json["parent"]);
            foreach (var other in others)
                if (other != null && Strip(other) is var name && name.StartsWith("item/") && name[5..] != Path.GetFileNameWithoutExtension(file)) pieces.Add(name[5..]);
        }
        return pieces;
    }

    static string? FirstModel(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                if ((string?)o["type"] is "minecraft:model" or "model" && o["model"] is JsonValue v) return (string?)v;
                foreach (var (_, child) in o)
                    if (FirstModel(child) is { } found) return found;
                return null;
            case JsonArray a:
                foreach (var child in a)
                    if (FirstModel(child) is { } found) return found;
                return null;
            default:
                return null;
        }
    }

    static Dictionary<string, string> Textures(string assets, string first)
    {
        var tex = new Dictionary<string, string>();
        string? model = first;
        for (var depth = 0; depth < 12 && model != null; depth++)
        {
            var path = Path.Combine(assets, "models", Strip(model).Replace('/', Path.DirectorySeparatorChar) + ".json");
            if (!File.Exists(path)) break;
            var json = Json.ReadNode(path);
            if (json?["textures"] is JsonObject t)
                foreach (var (k, v) in t)
                    if (v is JsonValue && !tex.ContainsKey(k)) tex[k] = (string)v!;
            model = (string?)json?["parent"];
        }
        return tex;
    }

    static string? Resolve(Dictionary<string, string> tex, string key)
    {
        for (var i = 0; i < 8 && tex.TryGetValue(key, out var v); i++)
        {
            if (!v.StartsWith('#')) return Strip(v);
            key = v[1..];
        }
        return null;
    }

    static string Strip(string id) => id.StartsWith("minecraft:") ? id["minecraft:".Length..] : id;
}

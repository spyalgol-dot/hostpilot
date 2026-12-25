using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Hangar, PaperMC's own plugin site: the second place to look for plugins on Paper and Purpur. Its answers are turned
/// into the shape Modrinth uses, with ids that start with "hangar:", so installing, updating everything, undoing and
/// changing the Minecraft version treat a plugin the same wherever it came from. Only files with a SHA-256 on Hangar
/// itself are downloaded; a plugin that lives on its maker's own site is pointed to instead.
/// </summary>
public static partial class Hangar
{
    const string Api = "https://hangar.papermc.io/api/v1", Prefix = "hangar:";

    public static bool Is(string? id) => id?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>Hangar's name for a project (its slug) from an id; throws when it can't be one.</summary>
    internal static string Slug(string id) =>
        id[(Is(id) ? Prefix.Length : 0)..].Split('@')[0] is var slug && ProjectName().IsMatch(slug) ? slug : throw new InvalidOperationException("That isn't a plugin on Hangar.");

    [GeneratedRegex(@"^[\w.\- ]{1,64}$")] private static partial Regex ProjectName();

    static string Q(string s) => Uri.EscapeDataString(s);

    // ---------- search ----------

    /// <summary>Search results in the shape of Modrinth's.</summary>
    public static async Task<JsonObject> SearchAsync(string query, string mc, CancellationToken ct = default)
    {
        var url = $"{Api}/projects?limit=25&offset=0&platform=PAPER{(mc.Length > 0 ? $"&version={Q(mc)}" : "")}{(query.Trim() is { Length: > 0 } q ? $"&query={Q(q)}" : "")}&sort=-downloads";
        return Hits(await Http.GetJsonAsync<JsonNode>(url, ct));
    }

    internal static JsonObject Hits(JsonNode? answer)
    {
        var hits = new JsonArray();
        foreach (var p in (answer?["result"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if ((string?)p["namespace"]?["slug"] is not { } slug || !ProjectName().IsMatch(slug)) continue;
            var owner = (string?)p["namespace"]?["owner"] ?? "";
            hits.Add(new JsonObject
            {
                ["project_id"] = Prefix + slug, ["title"] = (string?)p["name"] ?? slug, ["author"] = owner,
                ["downloads"] = (long?)p["stats"]?["downloads"] ?? 0, ["description"] = (string?)p["description"] ?? "",
                ["icon_url"] = (string?)p["avatarUrl"] is { } icon && icon.StartsWith("https://", StringComparison.Ordinal) ? icon : null,
                ["page"] = $"https://hangar.papermc.io/{Q(owner)}/{Q(slug)}",
            });
        }
        return new JsonObject { ["hits"] = hits };
    }

    // ---------- versions ----------

    static readonly ConcurrentDictionary<string, (DateTime at, JsonObject? version)> Recent = new();

    /// <summary>The newest finished version for this Minecraft version, in Modrinth's shape, or null. Remembered for ten minutes: Hangar allows 20 questions in 5 seconds.</summary>
    public static async Task<JsonObject?> LatestAsync(string id, string mc, CancellationToken ct = default)
    {
        var slug = Slug(id);
        var key = $"{slug}|{mc}";
        if (Recent.TryGetValue(key, out var r) && r.at > DateTime.UtcNow.AddMinutes(-10)) return Copy(r.version);
        var answer = await Http.GetJsonAsync<JsonNode>($"{Api}/projects/{Q(slug)}/versions?limit=25&offset=0&platform=PAPER{(mc.Length > 0 ? $"&platformVersion={Q(mc)}" : "")}", ct);
        var found = Newest(slug, answer, mc);
        Recent[key] = (DateTime.UtcNow, found);
        return Copy(found);
    }

    static JsonObject? Copy(JsonObject? v) => v?.DeepClone() as JsonObject;

    /// <summary>One exact version: "hangar:slug@name".</summary>
    public static async Task<JsonObject> VersionAsync(string id, CancellationToken ct = default)
    {
        var name = id.Split('@', 2).ElementAtOrDefault(1) ?? throw new InvalidOperationException("That isn't a version on Hangar.");
        return Shape(Slug(id), await Http.GetJsonAsync<JsonObject>($"{Api}/projects/{Q(Slug(id))}/versions/{Q(name)}", ct)
            ?? throw new InvalidOperationException("Hangar doesn't have that version any more."));
    }

    /// <summary>Hangar lists the newest first. A finished release goes before a snapshot or beta, however new that is.</summary>
    internal static JsonObject? Newest(string slug, JsonNode? answer, string mc)
    {
        var all = (answer?["result"] as JsonArray)?.OfType<JsonObject>()
            .Where(v => mc.Length == 0 || (v["platformDependencies"]?["PAPER"] as JsonArray)?.Any(x => (string?)x == mc) == true).ToList() ?? [];
        return (all.FirstOrDefault(v => string.Equals((string?)v["channel"]?["name"], "Release", StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault()) is { } best
            ? Shape(slug, best) : null;
    }

    internal static JsonObject Shape(string slug, JsonObject v)
    {
        var name = (string?)v["name"] ?? "";
        var download = v["downloads"]?["PAPER"];
        var files = new JsonArray();
        if ((string?)download?["downloadUrl"] is { } url && url.StartsWith("https://", StringComparison.Ordinal)
            && (string?)download["fileInfo"]?["sha256Hash"] is { Length: 64 } sha && (string?)download["fileInfo"]?["name"] is { } file
            && file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            files.Add(new JsonObject
            {
                ["filename"] = Path.GetFileName(file), ["url"] = url, ["primary"] = true, ["size"] = (long?)download["fileInfo"]?["sizeBytes"] ?? 0,
                ["hashes"] = new JsonObject { ["sha256"] = sha },
            });
        var needs = new JsonArray();
        foreach (var d in (v["pluginDependencies"]?["PAPER"] as JsonArray)?.OfType<JsonObject>() ?? [])
            if ((bool?)d["required"] == true && (string?)d["name"] is { } dep && ProjectName().IsMatch(dep))
                needs.Add(new JsonObject { ["dependency_type"] = "required", ["project_id"] = Prefix + dep, ["elsewhere"] = (string?)d["externalUrl"] is { Length: > 0 } });
        return new JsonObject
        {
            ["id"] = $"{Prefix}{slug}@{name}", ["project_id"] = Prefix + slug, ["name"] = $"{slug} {name}", ["version_number"] = name,
            ["loaders"] = new JsonArray("paper"), ["files"] = files, ["dependencies"] = needs,
        };
    }

    // ---------- installing ----------

    /// <summary>Downloads a version into a folder, checked against Hangar's SHA-256, and remembers what the file is.</summary>
    public static async Task<string> InstallAsync(JsonObject version, string dir, CancellationToken ct = default)
    {
        var slug = Slug((string)version["project_id"]!);
        if ((version["files"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault() is not { } file)
            throw new InvalidOperationException($"{slug} isn't kept on Hangar itself: its page links to the maker's own site. Download it there, then put the .jar in the server's plugins folder.");
        var name = Path.GetFileName((string)file["filename"]!);
        var path = Path.Combine(dir, name);
        await Http.DownloadAsync((string)file["url"]!, path, (string)file["hashes"]!["sha256"]!, null, ct);
        await using (var f = File.OpenRead(path))
            Remember(Convert.ToHexString(await SHA1.HashDataAsync(f, ct)).ToLowerInvariant(), (string)version["id"]!);
        return name;
    }

    // Which files came from Hangar, by SHA-1. By content and not per server, so copies, moves and undo need nothing extra.
    static readonly object Gate = new();
    static string NoteFile => Path.Combine(Paths.Root, "hangar-files.json");

    internal static void Remember(string sha1, string id)
    {
        lock (Gate)
        {
            var all = Read();
            all[sha1] = id;
            Json.Write(NoteFile, all);
        }
    }

    static Dictionary<string, string> Read() => File.Exists(NoteFile) ? Json.ReadOrSetAside<Dictionary<string, string>>(NoteFile) ?? [] : [];

    /// <summary>Adds what Hangar knows about the files Modrinth didn't recognise. </summary>
    internal static async Task AddVersionsAsync(IEnumerable<string> sha1, string mc, JsonObject current, JsonObject latest, CancellationToken ct)
    {
        Dictionary<string, string> known;
        lock (Gate) known = Read();
        foreach (var hash in sha1.Where(h => current[h] == null))
        {
            if (!known.TryGetValue(hash, out var id) || !Is(id)) continue;
            var at = id.Split('@', 2);
            current[hash] = new JsonObject { ["id"] = id, ["project_id"] = at[0], ["version_number"] = at.ElementAtOrDefault(1), ["files"] = new JsonArray() };
            try { if (await LatestAsync(at[0], mc, ct) is { } v && (v["files"] as JsonArray)?.Count > 0) latest[hash] = v; }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested) { } // no answer: no update to offer
        }
    }
}

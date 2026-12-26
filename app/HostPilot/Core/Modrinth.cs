using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>Modrinth's public API (no key needed).</summary>
public static class Modrinth
{
    const string Api = "https://api.modrinth.com/v2";

    /// <summary>Newest version of a project for this Minecraft version and loader, or null.</summary>
    public static Task<JsonObject?> LatestVersionAsync(string project, string mc, string loader, CancellationToken ct = default) =>
        LatestVersionAsync(project, mc, [loader], ct);

    /// <summary>The same for a server that takes several kinds (Paper runs Paper, Spigot and Bukkit plugins).</summary>
    public static async Task<JsonObject?> LatestVersionAsync(string project, string mc, string[] loaders, CancellationToken ct = default)
    {
        var url = $"{Api}/project/{Uri.EscapeDataString(project)}/version?loaders={Uri.EscapeDataString(JsonSerializer.Serialize(loaders))}" +
                  (mc.Length > 0 ? $"&game_versions={Uri.EscapeDataString(JsonSerializer.Serialize(new[] { mc }))}" : ""); // no mc: any version (modpacks pick their own)
        var versions = await Http.GetJsonAsync<JsonArray>(url, ct);
        // Modpacks come for one loader each, so there the newest wins whatever it runs on.
        return mc.Length > 0 ? Best(versions, loaders) : versions?.OfType<JsonObject>().FirstOrDefault();
    }

    /// <summary>
    /// The newest version made for the best-fitting loader. Some plugins publish a Paper and a Spigot file for the same
    /// release: a Paper server should get the Paper one even when the Spigot one went up a minute later.
    /// </summary>
    internal static JsonObject? Best(JsonArray? versions, string[] loaders)
    {
        var all = versions?.OfType<JsonObject>().ToList() ?? [];
        return loaders.Select(l => all.FirstOrDefault(v => (v["loaders"] as JsonArray)?.Any(x => (string?)x == l) == true))
                   .FirstOrDefault(v => v != null) ?? all.FirstOrDefault();
    }

    /// <summary>Every Minecraft version a project has a file for, on any of these loaders.</summary>
    public static async Task<HashSet<string>> GameVersionsAsync(string project, string[] loaders, CancellationToken ct = default) =>
        (await Http.GetJsonAsync<JsonArray>($"{Api}/project/{Uri.EscapeDataString(project)}/version?include_changelog=false&loaders={Uri.EscapeDataString(JsonSerializer.Serialize(loaders))}", ct))
        ?.OfType<JsonObject>().SelectMany(v => v["game_versions"] as JsonArray ?? []).Select(v => (string)v!).ToHashSet() ?? [];

    public static Task<string> InstallLatestAsync(string project, string mc, string loader, string dir, CancellationToken ct = default) =>
        InstallLatestAsync(project, mc, [loader], dir, ct);

    /// <summary>Downloads the primary file of the newest matching version into dir; returns the file name.</summary>
    public static async Task<string> InstallLatestAsync(string project, string mc, string[] loaders, string dir, CancellationToken ct = default) =>
        await InstallAsync(await LatestVersionAsync(project, mc, loaders, ct)
            ?? throw new InvalidOperationException($"{project} has no version for {loaders[0]} {mc} on Modrinth yet."), dir, ct);

    public static async Task<JsonObject> VersionAsync(string id, CancellationToken ct = default) =>
        await Http.GetJsonAsync<JsonObject>($"{Api}/version/{Uri.EscapeDataString(id)}", ct)
        ?? throw new InvalidOperationException("Modrinth doesn't have that version any more.");

    /// <summary>Downloads one version's primary file into dir; returns the file name.</summary>
    public static async Task<string> InstallAsync(JsonObject version, string dir, CancellationToken ct = default)
    {
        var files = version["files"]!.AsArray().OfType<JsonObject>().ToList();
        var file = files.FirstOrDefault(f => (bool?)f["primary"] == true) ?? files.FirstOrDefault()
            ?? throw new InvalidOperationException("Modrinth has no file for that version. Pick another version.");
        var name = Path.GetFileName((string)file["filename"]!); // a name, never a path out of dir
        await Http.DownloadAsync((string)file["url"]!, Path.Combine(dir, name), (string?)file["hashes"]?["sha1"], null, ct);
        return name;
    }
}

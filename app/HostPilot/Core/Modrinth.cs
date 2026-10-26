using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>Modrinth's public API (no key needed).</summary>
public static class Modrinth
{
    const string Api = "https://api.modrinth.com/v2";

    /// <summary>Newest version of a project for this Minecraft version and loader, or null.</summary>
    public static async Task<JsonObject?> LatestVersionAsync(string project, string mc, string loader, CancellationToken ct = default)
    {
        var url = $"{Api}/project/{Uri.EscapeDataString(project)}/version" +
                  $"?game_versions={Uri.EscapeDataString($"[\"{mc}\"]")}&loaders={Uri.EscapeDataString($"[\"{loader}\"]")}";
        var versions = await Http.GetJsonAsync<JsonArray>(url, ct);
        return versions?.OfType<JsonObject>().FirstOrDefault();
    }

    /// <summary>Downloads the primary file of the newest matching version into dir; returns the file name.</summary>
    public static async Task<string> InstallLatestAsync(string project, string mc, string loader, string dir, CancellationToken ct = default)
    {
        var v = await LatestVersionAsync(project, mc, loader, ct)
                ?? throw new InvalidOperationException($"{project} has no version for {loader} {mc} on Modrinth yet.");
        var files = v["files"]!.AsArray().OfType<JsonObject>().ToList();
        var file = files.FirstOrDefault(f => (bool?)f["primary"] == true) ?? files.First();
        var name = (string)file["filename"]!;
        await Http.DownloadAsync((string)file["url"]!, Path.Combine(dir, name), (string?)file["hashes"]?["sha1"], null, ct);
        return name;
    }
}

using System.Diagnostics;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Updates from GitHub Releases (same flow as the Syntrix PC Optimizer): find a newer release, download its
/// HostPilot-Setup.exe, run it silently. The installer closes HostPilot, installs over it and starts the new
/// version. Servers are separate processes, so they keep running and the new version re-attaches to them.
/// </summary>
public static class Updater
{
    const string Owner = "spyalgol-dot";
    const string Repo = "hostpilot";
    const string Asset = "HostPilot-Setup.exe";

    public sealed record Release(string Version, string Tag, string Url, long Size, string? Notes);

    public static Version Current { get; } = Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    static Release? _available;
    static DateTime _checked;

    public static Release? Available => _available;

    /// <summary>Asks GitHub at most every 6 hours unless forced. Never throws: no internet just means "no update".</summary>
    public static async Task<Release?> CheckAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && DateTime.UtcNow - _checked < TimeSpan.FromHours(6)) return _available;
        _checked = DateTime.UtcNow;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await Http.Client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return _available = null;
            var root = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!;
            var tag = (string?)root["tag_name"] ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || Normalize(latest) <= Current) return _available = null;
            var asset = root["assets"]?.AsArray().OfType<JsonObject>().FirstOrDefault(a => (string?)a["name"] == Asset);
            if (asset == null) return _available = null;
            return _available = new Release(Normalize(latest).ToString(3), tag, (string)asset["browser_download_url"]!,
                (long?)asset["size"] ?? 0, (string?)root["body"]);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return _available;
        }
    }

    /// <summary>Downloads the installer and starts it silently; the caller then quits the app.</summary>
    public static async Task InstallAsync(Release r, IProgress<string> log, CancellationToken ct = default)
    {
        if (!r.Url.StartsWith($"https://github.com/{Owner}/{Repo}/releases/download/", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected download location.");
        var file = Path.Combine(Paths.Cache, $"HostPilot-Setup-{r.Version}.exe");
        log.Report($"Downloading HostPilot {r.Version}…");
        await Http.DownloadAsync(r.Url, file, null, log, ct);
        if (r.Size > 0 && new FileInfo(file).Length != r.Size)
            throw new InvalidOperationException("The download was incomplete; try again.");
        log.Report("Installing; HostPilot restarts by itself in a few seconds.");
        Process.Start(new ProcessStartInfo(file, "/S") { UseShellExecute = true });
    }

    static Version Normalize(Version v) => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));
}

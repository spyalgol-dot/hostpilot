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

    /// <summary>ApiUrl + NeedsLogin: the account's public pages aren't visible anonymously, so download through the API with the gh login.</summary>
    public sealed record Release(string Version, string Tag, string Url, string ApiUrl, long Size, string? Notes, bool NeedsLogin);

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
            var url = $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
            var token = (string?)null;
            using var res0 = await Http.Client.SendAsync(Api(url, null), ct);
            var res = res0;
            // GitHub hides this account's public pages from visitors who aren't logged in (they get 404),
            // so fall back to the gh CLI login on this PC, which can see its own repos.
            if (res0.StatusCode == System.Net.HttpStatusCode.NotFound && (token = await GhTokenAsync()) != null)
                res = await Http.Client.SendAsync(Api(url, token), ct);
            using var _ = res;
            if (!res.IsSuccessStatusCode) return _available = null;
            var root = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!;
            var tag = (string?)root["tag_name"] ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || Normalize(latest) <= Current) return _available = null;
            var asset = root["assets"]?.AsArray().OfType<JsonObject>().FirstOrDefault(a => (string?)a["name"] == Asset);
            if (asset == null) return _available = null;
            return _available = new Release(Normalize(latest).ToString(3), tag, (string)asset["browser_download_url"]!,
                (string)asset["url"]!, (long?)asset["size"] ?? 0, (string?)root["body"], token != null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return _available;
        }
    }

    /// <summary>Downloads the installer and starts it silently; the caller then quits the app.</summary>
    public static async Task InstallAsync(Release r, IProgress<string> log, CancellationToken ct = default)
    {
        if (!r.Url.StartsWith($"https://github.com/{Owner}/{Repo}/releases/download/", StringComparison.Ordinal) ||
            !r.ApiUrl.StartsWith($"https://api.github.com/repos/{Owner}/{Repo}/releases/assets/", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected download location.");
        var file = Path.Combine(Paths.Cache, $"HostPilot-Setup-{r.Version}.exe");
        log.Report($"Downloading HostPilot {r.Version}…");
        if (r.NeedsLogin)
        {
            var token = await GhTokenAsync() ?? throw new InvalidOperationException("Log in to GitHub again with: gh auth login");
            // The API answers with a redirect to a signed download link; HttpClient drops the token on that hop.
            await Http.DownloadAsync(r.ApiUrl, file, null, log, ct, req =>
            {
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.ParseAdd("application/octet-stream");
            });
        }
        else await Http.DownloadAsync(r.Url, file, null, log, ct);
        if (r.Size > 0 && new FileInfo(file).Length != r.Size)
            throw new InvalidOperationException("The download was incomplete; try again.");
        log.Report("Installing; HostPilot restarts by itself in a few seconds.");
        Process.Start(new ProcessStartInfo(file, "/S") { UseShellExecute = true });
    }

    static HttpRequestMessage Api(string url, string? token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (token != null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    /// <summary>The GitHub CLI's login token on this PC (never stored or logged), or null without gh.</summary>
    static async Task<string?> GhTokenAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("gh", "auth token") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token = (await p.StandardOutput.ReadToEndAsync(timeout.Token)).Trim();
            await p.WaitForExitAsync(timeout.Token);
            return p.ExitCode == 0 && token.Length > 0 ? token : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    static Version Normalize(Version v) => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));
}

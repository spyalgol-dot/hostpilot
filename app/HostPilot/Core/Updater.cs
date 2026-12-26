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
    /// <summary>The file on a release that fits this computer.</summary>
    internal static readonly string Asset = OperatingSystem.IsWindows() ? "HostPilot-Setup.exe"
        : $"HostPilot-linux-{(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64")}.tar.gz";

    /// <summary>ApiUrl + NeedsLogin: the account's public pages aren't visible anonymously, so download through the API with the gh login.</summary>
    /// <param name="Sha256">The installer's fingerprint, which GitHub works out itself when a release is uploaded.</param>
    public sealed record Release(string Version, string Tag, string Url, string ApiUrl, long Size, string? Sha256, string? Notes, bool NeedsLogin);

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
            // "Too many questions" says nothing about releases, so an update found before stays.
            if (!res.IsSuccessStatusCode) return res.StatusCode == System.Net.HttpStatusCode.NotFound ? _available = null : _available;
            return _available = Newer(Json.ParseOrNull(await res.Content.ReadAsStringAsync(ct)), Current, token != null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return _available;
        }
    }

    /// <summary>GitHub's answer as an update, or null when it isn't newer than <paramref name="current"/> or has no installer.</summary>
    internal static Release? Newer(JsonNode? root, Version current, bool needsLogin)
    {
        var tag = (string?)root?["tag_name"] ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || Normalize(latest) <= current) return null;
        var asset = (root!["assets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(a => (string?)a["name"] == Asset);
        if ((string?)asset?["browser_download_url"] is not { } url || (string?)asset["url"] is not { } apiUrl) return null;
        return new(Normalize(latest).ToString(3), tag, url, apiUrl, (long?)asset["size"] ?? 0, Fingerprint((string?)asset["digest"]), (string?)root["body"], needsLogin);
    }

    /// <summary>"sha256:…" as its 64 letters and digits; null for anything else.</summary>
    internal static string? Fingerprint(string? digest) =>
        digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest[7..].All(char.IsAsciiHexDigit) ? digest[7..].ToLowerInvariant() : null;

    /// <summary>Downloads the installer and starts it silently; the caller then quits the app.</summary>
    public static async Task InstallAsync(Release r, IProgress<string> log, CancellationToken ct = default)
    {
        if (!r.Url.StartsWith($"https://github.com/{Owner}/{Repo}/releases/download/", StringComparison.Ordinal) ||
            !r.ApiUrl.StartsWith($"https://api.github.com/repos/{Owner}/{Repo}/releases/assets/", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected download location.");
        // Whatever this downloads runs on the PC, so nothing starts without a fingerprint that fits.
        if (r.Sha256 == null) throw new InvalidOperationException($"GitHub has no fingerprint for this installer, so HostPilot can't check it. Get it yourself from github.com/{Owner}/{Repo}/releases.");
        if (!OperatingSystem.IsWindows() && !LinuxInstall.CanReplaceItself(AppContext.BaseDirectory))
            throw new InvalidOperationException("HostPilot can only update itself when it runs in the background. Run \"hostpilot install\" on that computer once.");
        var file = Path.Combine(Paths.Cache, $"HostPilot-Setup-{r.Version}{(OperatingSystem.IsWindows() ? ".exe" : ".tar.gz")}");
        foreach (var old in Directory.GetFiles(Paths.Cache, "HostPilot-Setup-*")) try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        log.Report($"Downloading HostPilot {r.Version}…");
        if (r.NeedsLogin)
        {
            var token = await GhTokenAsync() ?? throw new InvalidOperationException("Log in to GitHub again with: gh auth login");
            // The API answers with a redirect to a signed download link; HttpClient drops the token on that hop.
            await Http.DownloadAsync(r.ApiUrl, file, r.Sha256, log, ct, req =>
            {
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.ParseAdd("application/octet-stream");
            });
        }
        else await Http.DownloadAsync(r.Url, file, r.Sha256, log, ct);
        if (r.Size > 0 && new FileInfo(file).Length != r.Size)
            throw new InvalidOperationException("The download was incomplete; try again.");
        log.Report("The download matches its fingerprint. Installing; HostPilot restarts by itself in a few seconds.");
        if (!OperatingSystem.IsWindows())
        {
            await LinuxInstall.ReplaceAsync(file, AppContext.BaseDirectory, ct);
            File.Delete(file);
            return;
        }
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

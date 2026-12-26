using System.Diagnostics;
using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// Valve's SteamCMD, kept in HostPilot's data folder: downloads and updates dedicated servers that Steam gives out
/// without an account (anonymous login). Nothing is installed system-wide.
/// </summary>
public static class SteamCmd
{
    // Valve's official download (developer.valvesoftware.com/wiki/SteamCMD).
    const string ZipUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    static string Exe => Path.Combine(Paths.SteamCmd, "steamcmd.exe");
    static readonly SemaphoreSlim _one = new(1, 1); // SteamCMD can't run twice from one folder

    static async Task EnsureAsync(IProgress<string> log, CancellationToken ct)
    {
        if (File.Exists(Exe)) return;
        log.Report("Downloading SteamCMD (Valve's server downloader)…");
        var zip = Path.Combine(Paths.SteamCmd, "steamcmd.zip");
        await Http.DownloadAsync(ZipUrl, zip, null, log, ct);
        ZipFile.ExtractToDirectory(zip, Paths.SteamCmd, true);
        File.Delete(zip);
    }

    /// <summary>Installs or updates a game server into dir. Same call for both: Steam only downloads what changed.</summary>
    public static async Task InstallAsync(int appId, string dir, IProgress<string> log, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            await EnsureAsync(log, ct);
            // The first run updates SteamCMD itself and sometimes stops there: one more try then does the download.
            for (var attempt = 1; ; attempt++)
            {
                var (code, ok, error) = await RunAsync(appId, dir, log, ct);
                if (ok) return;
                if (attempt >= 2)
                    throw new InvalidOperationException(error ?? $"SteamCMD couldn't download the server (exit code {code}). Try again in a minute.");
                log.Report("SteamCMD updated itself; trying again…");
            }
        }
        finally { _one.Release(); }
    }

    static async Task<(int code, bool ok, string? error)> RunAsync(int appId, string dir, IProgress<string> log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            WorkingDirectory = Paths.SteamCmd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in new[] { "+force_install_dir", Path.GetFullPath(dir), "+login", "anonymous", "+app_update", appId.ToString(), "validate", "+quit" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("SteamCMD didn't start.");
        var ok = false;
        string? error = null;
        var lastProgress = DateTime.MinValue;
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            l = l.Trim();
            if (l.Contains($"Success! App '{appId}'")) ok = true;
            if (l.StartsWith("ERROR!")) error = l;
            // Progress lines come many times a second: a few are enough for the panel.
            if (l.Contains("Update state") && DateTime.UtcNow - lastProgress < TimeSpan.FromSeconds(5)) return;
            if (l.Contains("Update state")) lastProgress = DateTime.UtcNow;
            log.Report(l);
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); }
            catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { /* it just ended */ }
            throw;
        }
        return (p.ExitCode, ok, error);
    }
}

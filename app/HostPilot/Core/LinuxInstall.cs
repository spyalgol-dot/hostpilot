using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// HostPilot on Linux: a program without a window that systemd keeps running for one user. No root needed, except when the
/// system wants it for "keep this user's programs running after they log out".
/// </summary>
public static class LinuxInstall
{
    public const string Service = "hostpilot.service";
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string Env(string name, string otherwise) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : otherwise;

    public static string Program => Path.Combine(Home, ".local", "lib", "hostpilot");
    public static string Command => Path.Combine(Home, ".local", "bin", "hostpilot");
    public static string UnitFile => Path.Combine(Env("XDG_CONFIG_HOME", Path.Combine(Home, ".config")), "systemd", "user", Service);

    /// <summary>
    /// KillMode=process: the servers are programs of their own and keep running while HostPilot restarts or updates.
    /// Exit code 2 is "this can't work until someone changes something", so trying again every 3 seconds helps nobody.
    /// </summary>
    internal static string Unit(string program, string? dataFolder)
    {
        return $"""
            [Unit]
            Description=HostPilot, your own game servers

            [Service]
            ExecStart={Quoted(Path.Combine(program, "hostpilot"))} run
            {(dataFolder == null ? "" : $"Environment={Quoted("HOSTPILOT_HOME=" + dataFolder)}\n")}Restart=always
            RestartSec=3
            RestartPreventExitStatus=2
            KillMode=process
            TimeoutStopSec=120

            [Install]
            WantedBy=default.target

            """;
        // systemd reads \ and " as its own inside quotes, and % as the start of a name to fill in.
        static string Quoted(string s) => "\"" + s.Replace("\\", @"\\").Replace("\"", "\\\"").Replace("%", "%%").Replace("$", "$$") + "\"";
    }

    /// <summary>An update swaps the program's folder and lets systemd start the new one, so both have to be HostPilot's own.</summary>
    public static bool CanReplaceItself(string running) =>
        Path.TrimEndingDirectorySeparator(running) == Program && Environment.GetEnvironmentVariable("INVOCATION_ID") is { Length: > 0 };

    /// <summary>Puts the program in a .tar.gz in the place of the one in <paramref name="program"/>. All of it, or nothing.</summary>
    public static async Task ReplaceAsync(string tarGz, string program, CancellationToken ct = default)
    {
        program = Path.TrimEndingDirectorySeparator(program);
        var fresh = program + ".new";
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        Directory.CreateDirectory(fresh);
        await using (var zip = new GZipStream(File.OpenRead(tarGz), CompressionMode.Decompress))
            await TarFile.ExtractToDirectoryAsync(zip, fresh, overwriteFiles: false, ct);
        var inside = Path.Combine(fresh, "hostpilot");
        if (!File.Exists(Path.Combine(inside, "hostpilot")) || !Directory.Exists(Path.Combine(inside, "wwwroot"))) throw new InvalidDataException("That download isn't HostPilot for Linux.");
        Swap(inside, program);
        Directory.Delete(fresh, true);
    }

    /// <summary>The old folder stays as ".old" until the new program has started: it's still running from there.</summary>
    internal static void Swap(string from, string program)
    {
        ClearOld(program);
        var old = program + ".old";
        if (Directory.Exists(program)) Directory.Move(program, old);
        try { Directory.Move(from, program); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (Directory.Exists(old)) Directory.Move(old, program);
            throw;
        }
    }

    public static void ClearOld(string program)
    {
        var old = Path.TrimEndingDirectorySeparator(program) + ".old";
        if (Directory.Exists(old)) Directory.Delete(old, true);
    }

    /// <summary>Runs one of the system's own commands. The exit code, or -1 when it isn't there, and what it said.</summary>
    public static async Task<(int Code, string Said)> RunAsync(string program, params string[] args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var said = await Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
            await p.WaitForExitAsync();
            return (p.ExitCode, string.Concat(said).Trim());
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, ""); }
    }

    /// <summary>Is the whole computer going down, and not only this program?</summary>
    public static async Task<bool> PcIsStoppingAsync() => (await RunAsync("systemctl", "is-system-running")).Said == "stopping";
}

using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Terraria's own dedicated server. It isn't on Steam for people without the game, so it comes from terraria.org as a
/// zip, into "server" inside the server's folder. The world, the settings and the ban list stay outside that, so an
/// update can replace the program and nothing else.
/// </summary>
public static partial class Terraria
{
    public const string ConfigFile = "hostpilot-serverconfig.txt";
    const string Site = "https://terraria.org/api/";
    /// <summary>What to download when the list of versions can't be read.</summary>
    const string Known = "terraria-server-1462.zip";
    const string VersionFile = "version.txt";

    /// <summary>Downloads the newest server into dir, or says it's there already. Also how it updates.</summary>
    public static async Task InstallAsync(string dir, IProgress<string> log, CancellationToken ct)
    {
        var file = Known;
        try { file = Newest(await Http.Client.GetStringAsync(Site + "get/dedicated-servers-names", ct)) ?? Known; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { /* the one HostPilot knows */ }
        var version = Version(file);
        var home = Path.Combine(dir, "server");
        var mark = Path.Combine(home, VersionFile);
        if (File.Exists(mark) && File.ReadAllText(mark).Trim() == version)
        {
            log.Report($"Terraria {version} is the newest.");
            return;
        }
        log.Report($"Downloading the Terraria {version} server from terraria.org…");
        var zip = Path.Combine(dir, "terraria-server.zip");
        var fresh = Path.Combine(dir, "server.new");
        try
        {
            await Http.DownloadAsync($"{Site}download/pc-dedicated-server/{file}", zip, null, log, ct);
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            Unpack(zip, fresh);
            File.WriteAllText(Path.Combine(fresh, VersionFile), version);
            if (Directory.Exists(home)) Directory.Delete(home, true);
            Directory.Move(fresh, home);
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        }
        log.Report("Up to date.");
    }

    /// <summary>
    /// The Windows server is built on Microsoft's XNA, like the game. Steam puts it on a PC with the game; without it the
    /// server hangs at the start without a word. It comes with Microsoft's own terms, so the host installs it.
    /// </summary>
    public static readonly GamePart Xna = new("Microsoft XNA Framework 4.0",
        "Terraria's server needs Microsoft XNA Framework 4.0, and this PC doesn't have it. It's free and small. Install it from Microsoft, then press Start. A PC with Terraria from Steam already has it.",
        "https://www.microsoft.com/en-us/download/details.aspx?id=20914");

    public static GamePart? Missing(string dir) => Missing(dir, Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    internal static GamePart? Missing(string dir, string windows)
    {
        var home = Path.Combine(dir, "server");
        return !Directory.Exists(Path.Combine(windows, "Microsoft.NET", "assembly", "GAC_32", XnaDll))
            && !File.Exists(Path.Combine(home, XnaDll + ".dll"))
            && Uses(Path.Combine(home, "TerrariaServer.exe")).Contains(XnaDll) ? Xna : null;
    }

    const string XnaDll = "Microsoft.Xna.Framework";

    /// <summary>The libraries a .NET program asks for by name; none for anything else.</summary>
    internal static IReadOnlyList<string> Uses(string exe)
    {
        try
        {
            using var pe = new PEReader(File.OpenRead(exe));
            if (!pe.HasMetadata) return [];
            var data = pe.GetMetadataReader();
            return data.AssemblyReferences.Select(h => data.GetString(data.GetAssemblyReference(h).Name)).ToList();
        }
        catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The newest PC server in terraria.org's list of file names.</summary>
    internal static string? Newest(string list) =>
        Name().Matches(list).Select(m => m.Value).OrderByDescending(n => Name().Match(n).Groups[1].Value, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>"terraria-server-1462.zip" is Terraria 1.4.6.2.</summary>
    internal static string Version(string file) => string.Join('.', Name().Match(file).Groups[1].Value.ToCharArray());

    /// <summary>The zip holds a version folder with one folder per system: only the Windows one goes in.</summary>
    internal static void Unpack(string zip, string into)
    {
        using var z = ZipFile.OpenRead(zip);
        var exe = z.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("Windows/TerrariaServer.exe", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The download from terraria.org has no Windows server in it. Try again later.");
        var root = exe.FullName.Replace('\\', '/')[..^"TerrariaServer.exe".Length];
        var home = Path.GetFullPath(into) + Path.DirectorySeparatorChar;
        foreach (var e in z.Entries)
        {
            var name = e.FullName.Replace('\\', '/');
            if (!name.StartsWith(root, StringComparison.OrdinalIgnoreCase) || name.EndsWith('/')) continue;
            var dest = Path.GetFullPath(Path.Combine(into, name[root.Length..]));
            if (!dest.StartsWith(home, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The download from terraria.org has a file that would land outside its folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
        }
    }

    /// <summary>The settings file: written once, then only what HostPilot looks after is kept in step.</summary>
    public static void Prepare(GameSetup s)
    {
        var path = Path.Combine(s.Dir, ConfigFile);
        var worlds = Path.Combine(s.Dir, "worlds");
        Directory.CreateDirectory(worlds);
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() :
        [
            "# Terraria's server settings. HostPilot keeps the world, port, maxplayers and password lines in step with its own Settings page.",
            "# World size for a new world: 1 small, 2 medium, 3 large. It counts only while there is no world yet.",
            "autocreate=2",
            "# 0 classic, 1 expert, 2 master, 3 journey. For a new world too.",
            "difficulty=0",
            $"worldname={s.Name}",
            "motd=",
            "secure=1",
            "language=en-US", // the console says when it's ready in this language
            "upnp=0", // HostPilot opens the router itself, when that's how friends join
        ];
        void Set(string key, string value)
        {
            var at = lines.FindIndex(l => l.TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
            if (at < 0) lines.Add($"{key}={value}");
            else lines[at] = $"{key}={value}";
        }
        Set("world", Path.Combine(worlds, "world.wld"));
        Set("worldpath", worlds);
        Set("port", s.Port.ToString());
        Set("maxplayers", Math.Clamp(s.MaxPlayers, 1, 255).ToString());
        Set("password", s.Password ?? "");
        Files.WriteAtomic(path, string.Join(Environment.NewLine, lines) + Environment.NewLine);
    }

    [GeneratedRegex(@"terraria-server-(\d{4,5})\.zip")] private static partial Regex Name();
}

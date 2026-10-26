using System.Text.RegularExpressions;

namespace HostPilot.Core;

public sealed record AutoMcsServer(string Folder, string Name, string Type, string Version, string? Build,
    int? RamGb, List<string> LaunchArgs, bool Running);

/// <summary>Reads Auto-MCS servers and COPIES them in. The Auto-MCS folder is never modified.</summary>
public static class AutoMcsImport
{
    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".auto-mcs", "Servers");

    public static List<AutoMcsServer> Scan(string? root = null)
    {
        root ??= Root;
        if (!Directory.Exists(root)) return [];
        var found = new List<AutoMcsServer>();
        foreach (var dir in Directory.GetDirectories(root))
        {
            var iniPath = Path.Combine(dir, "auto-mcs.ini");
            if (!File.Exists(iniPath)) iniPath = Path.Combine(dir, ".auto-mcs.ini");
            if (!File.Exists(iniPath)) continue;
            var ini = ReadIni(File.ReadAllText(iniPath));
            var start = Path.Combine(dir, "Start.bat");
            found.Add(new AutoMcsServer(
                dir,
                ini.GetValueOrDefault("serverName") ?? Path.GetFileName(dir),
                ini.GetValueOrDefault("serverType") ?? "vanilla",
                ini.GetValueOrDefault("serverVersion") ?? "",
                ini.GetValueOrDefault("serverBuild"),
                int.TryParse(ini.GetValueOrDefault("allocatedMemory"), out var gb) ? gb : null,
                File.Exists(start) ? ParseLaunchArgs(File.ReadAllText(start)) : ["-jar", "server.jar", "nogui"],
                Files.IsLocked(Path.Combine(dir, LevelName(dir), "session.lock"))));
        }
        return found;
    }

    /// <summary>Flat key → value of an Auto-MCS ini ("key = value" lines; sections ignored).</summary>
    public static Dictionary<string, string> ReadIni(string text)
    {
        var d = new Dictionary<string, string>();
        foreach (var line in text.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0 || line.TrimStart().StartsWith('[') || line.TrimStart().StartsWith(';')) continue;
            d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return d;
    }

    /// <summary>The part of a Start.bat after the JVM flags: from "-jar x" or "@args.txt" to the end.</summary>
    public static List<string> ParseLaunchArgs(string startBat)
    {
        var line = startBat.Split('\n').FirstOrDefault(l => l.Contains("java", StringComparison.OrdinalIgnoreCase)) ?? "";
        var tokens = Regex.Matches(line, "\"([^\"]*)\"|(\\S+)").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value).ToList();
        var at = tokens.FindIndex(t => t == "-jar" || t.StartsWith('@'));
        return at < 0 ? ["-jar", "server.jar", "nogui"] : tokens[at..];
    }

    public static async Task<string> ImportAsync(AutoMcsServer s, IProgress<string> log, CancellationToken ct = default)
    {
        if (Files.IsLocked(Path.Combine(s.Folder, LevelName(s.Folder), "session.lock")))
            throw new InvalidOperationException($"\"{s.Name}\" is running in Auto-MCS. Stop it there first.");
        var dir = Paths.NewServerDir(s.Name);
        try
        {
            var files = Directory.GetFiles(s.Folder, "*", SearchOption.AllDirectories);
            log.Report($"Copying {files.Length:N0} files…");
            var done = 0;
            foreach (var src in files)
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(s.Folder, src);
                var name = Path.GetFileName(rel);
                if (name == "session.lock" || name.StartsWith("hs_err_pid") || name.StartsWith("replay_pid")) continue;
                var dst = Path.Combine(dir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                await using (var i = File.OpenRead(src))
                await using (var o = File.Create(dst))
                    await i.CopyToAsync(o, ct);
                if (++done % 500 == 0) log.Report($"  {done * 100 / files.Length}%");
            }
            new ServerConfig
            {
                Name = s.Name,
                McVersion = s.Version,
                Loader = s.Type,
                LoaderVersion = s.Build,
                RamMb = (s.RamGb ?? (s.Type == "vanilla" ? 4 : 6)) * 1024,
                LaunchArgs = s.LaunchArgs,
                ImportedFrom = s.Folder,
            }.Save(dir);
            log.Report("Imported.");
            return dir;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
            throw;
        }
    }

    static string LevelName(string dir) =>
        PropertiesFile.Load(Path.Combine(dir, "server.properties")).Get("level-name") ?? "world";
}

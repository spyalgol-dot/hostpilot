using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>Why a Minecraft server crashed: the cause in words, and which mod to blame, from the crash report or the log.</summary>
public static partial class CrashReport
{
    /// <summary>One thing to try. <paramref name="Install"/>: the Modrinth project that is missing, when it's a well-known one.</summary>
    public sealed record Fix(string File, string Name, string Why, string? Install = null);

    public sealed record Report(string File, DateTime Time, string? Cause, string? Hint, List<Fix> Fixes, string Text);

    /// <summary>
    /// Libraries other mods ask for by id, and their Modrinth page. Only these are offered for download: a page that just
    /// happens to have the same name as a mod's id could be anyone's.
    /// </summary>
    static readonly Dictionary<string, string> Libraries = new()
    {
        ["fabric-api"] = "fabric-api", ["fabric"] = "fabric-api", ["fabric-language-kotlin"] = "fabric-language-kotlin",
        ["cloth-config"] = "cloth-config", ["cloth-config2"] = "cloth-config", ["cloth_config"] = "cloth-config",
        ["architectury"] = "architectury-api", ["yet_another_config_lib_v3"] = "yacl", ["geckolib"] = "geckolib", ["balm"] = "balm",
        ["collective"] = "collective", ["kotlinforforge"] = "kotlin-for-forge", ["owo"] = "owo-lib", ["owo-lib"] = "owo-lib",
        ["puzzleslib"] = "puzzles-lib", ["moonlight"] = "moonlight", ["resourcefullib"] = "resourceful-lib", ["terrablender"] = "terrablender",
        ["forgeconfigapiport"] = "forge-config-api-port", ["curios"] = "curios", ["trinkets"] = "trinkets",
    };

    /// <summary>The last crash, or null when nothing readable was left behind.</summary>
    public static Report? Read(ServerInstance s)
    {
        var log = new FileInfo(Path.Combine(s.Dir, "logs", "latest.log"));
        var logText = log.Exists ? Tail(log.FullName) : null;
        var dir = Path.Combine(s.Dir, "crash-reports");
        var newest = Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles("*.txt").MaxBy(f => f.LastWriteTimeUtc) : null;
        // A server that dies before the game is up (a mod that needs another one) only says so in its log.
        // And a report from last week says nothing about this crash.
        var report = newest != null && !(logText != null && (NeedsRegex().IsMatch(logText) || ForgeNeedsRegex().IsMatch(logText)))
                     && (!log.Exists || log.LastWriteTimeUtc - newest.LastWriteTimeUtc < TimeSpan.FromMinutes(10)) ? newest : null;
        if ((report != null ? File.ReadAllText(report.FullName) : logText) is not { } text) return null;
        var fixes = Blame(text, s.IsMinecraft ? Mods.List(s) : []);
        if (report == null && fixes.Count == 0 && !text.Contains("OutOfMemoryError")) return null; // an ordinary log explains nothing
        return new Report((report ?? log).Name, (report ?? log).LastWriteTime,
            text.Split('\n').FirstOrDefault(l => l.StartsWith("Description:"))?["Description:".Length..].Trim(),
            text.Contains("java.lang.OutOfMemoryError") ? "It ran out of memory. Give this server more RAM in Settings." : null,
            fixes, text.Length > 60_000 ? report != null ? text[..60_000] : text[^60_000..] : text);
    }

    static string Tail(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Seek(-Math.Min(fs.Length, 512 << 10), SeekOrigin.End);
        using var r = new StreamReader(fs);
        return r.ReadToEnd();
    }

    /// <summary>The installed, switched-on mods this text blames, likeliest first.</summary>
    internal static List<Fix> Blame(string text, List<Mods.Installed> mods)
    {
        var found = new List<Fix>();
        void Add(string? id, string why, string? missing = null)
        {
            if (mods.FirstOrDefault(m => m.Enabled && m.Id != null && string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } mod) return;
            if (mod.Id is "hostpilot-link" or "fabric-api" || found.Any(f => f.File == mod.File)) return; // in every trace, never the cause
            found.Add(new(mod.File, mod.Name, why, missing != null && !mods.Any(m => m.Id == missing) ? Libraries.GetValueOrDefault(missing) : null));
        }

        // The loader says it outright: "Mod 'Foo' (foo) 1.0 requires any version of bar, which is missing!"
        foreach (Match m in NeedsRegex().Matches(text))
            Add(m.Groups["id"].Value, m.Groups["why"].Value.Replace("'", ""), MissingRegex().Match(m.Groups["why"].Value) is { Success: true } n ? n.Groups[1].Value : null);
        foreach (Match m in ForgeNeedsRegex().Matches(text))
        {
            var missing = m.Groups["has"].Value.Contains("MISSING", StringComparison.OrdinalIgnoreCase);
            Add(m.Groups["by"].Value, missing ? $"needs {m.Groups["id"].Value}, which is missing" : $"needs another version of {m.Groups["id"].Value}", missing ? m.Groups["id"].Value : null);
        }
        // From here on the full mod list would blame everyone: it comes after this line in a crash report.
        var end = text.IndexOf("-- System Details --", StringComparison.Ordinal);
        foreach (Match m in SuspectRegex().Matches(text)) // Fabric and Forge print these inside the system details
        foreach (Match id in InBracketsRegex().Matches(m.Value))
            Add(id.Groups[1].Value, "is named in the crash report");
        var trace = end > 0 ? text[..end] : text;
        foreach (Match m in ForgeModRegex().Matches(trace)) Add(m.Groups[1].Value, "failed to load");
        if (end > 0) // only in a real crash report: a log names mods for a hundred harmless reasons
            foreach (Match m in TraceRegex().Matches(trace))
                Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value, "was running when it crashed");
        return found;
    }

    [GeneratedRegex(@"- Mod '[^'\n]+' \((?<id>[^)\s]+)\) \S+ (?<why>(?:requires|is incompatible with) [^\n!]+)")]
    private static partial Regex NeedsRegex();
    [GeneratedRegex(@"of (?:mod )?(?:'[^']+' \()?([a-z0-9_-]+)\)?, which is missing")]
    private static partial Regex MissingRegex();
    [GeneratedRegex(@"Mod ID: '(?<id>[^']+)', Requested by: '(?<by>[^']+)', Expected range: '[^']*', Actual version: '(?<has>[^']*)'")]
    private static partial Regex ForgeNeedsRegex();
    [GeneratedRegex(@"Suspected Mods?:[^\n]*(?:\n[ \t]+[^\n]*\([a-z0-9_]+\), Version:[^\n]*)*")]
    private static partial Regex SuspectRegex();
    [GeneratedRegex(@"\(([a-z0-9_-]+)\)")]
    private static partial Regex InBracketsRegex();
    [GeneratedRegex(@"^-- (?:MOD|Mod loading issue for:) ([a-z0-9_]+) --", RegexOptions.Multiline)]
    private static partial Regex ForgeModRegex();
    [GeneratedRegex(@"from mod ([a-z0-9_-]+)|TRANSFORMER/([a-z0-9_]+)@|\w+\$[a-z]{3}\d{3}\$([a-z][a-z0-9_-]*)\$")]
    private static partial Regex TraceRegex();
}

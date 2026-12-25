using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Every mod or plugin to its newest version in one go. All downloads finish before anything on the server changes, and
/// a server that no longer starts gets its old files back by itself (<see cref="SafeChange"/>). The last round can be
/// undone later too, without touching what was built since.
/// </summary>
public static class ModUpdates
{
    /// <summary>One file to swap: null <paramref name="Old"/> is a new file (something an update needs).</summary>
    public sealed record Swap(string Name, string? Old, string New, string? OldVersion, string? Version);

    /// <summary>What the last round did. <see cref="Done.Kept"/> says where each old file is, in the server's removed-mods folder.</summary>
    public sealed record Done(DateTime Time, List<Swap> Swaps, Dictionary<string, string> Kept);

    static string NoteFile(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "last-mod-update.json");
    static string Stage(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "mod-updates");
    static string Removed(ServerInstance s) => Path.Combine(Paths.Backups, s.Id, "removed-mods");

    /// <summary>The last round, as long as every file it brought is still there to be taken out again.</summary>
    public static Done? Last(ServerInstance s) =>
        File.Exists(NoteFile(s)) && Json.ReadOrSetAside<Done>(NoteFile(s)) is { } d
        && d.Swaps.All(x => File.Exists(Path.Combine(Mods.ModsDir(s), x.New)) && (x.Old == null || File.Exists(Path.Combine(Removed(s), d.Kept[x.Old]))))
            ? d : null;

    public static async Task<string> UpdateAllAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        log.Report("Looking for newer versions…");
        var mods = Mods.List(s);
        var info = await Mods.LookupAsync(s, mods, ct);
        var have = info.Select(kv => (string?)kv.Value?["projectId"]).OfType<string>().ToHashSet();
        var stage = Stage(s);
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);
        try
        {
            var swaps = new List<Swap>();
            var needs = new Queue<string>();
            async Task Get(JsonObject version, Mods.Installed? old)
            {
                var file = await Modrinth.InstallAsync(version, stage, ct);
                var name = old?.Name ?? (string?)version["name"] ?? file;
                swaps.Add(new(name, old?.File, old is { Enabled: false } ? file + ".disabled" : file, old?.Version, (string?)version["version_number"]));
                if (old is { Enabled: false }) File.Move(Path.Combine(stage, file), Path.Combine(stage, file + ".disabled"), true);
                foreach (var d in (version["dependencies"] as JsonArray)?.OfType<JsonObject>() ?? [])
                    if ((string?)d["dependency_type"] == "required" && (string?)d["project_id"] is { } id && have.Add(id)) needs.Enqueue(id);
                log.Report(old == null ? $"Also needed: {file}" : $"Downloaded {name} {(string?)version["version_number"]}");
            }
            foreach (var m in mods)
                if ((string?)info[m.File]?["updateId"] is { } id) await Get(await Modrinth.VersionAsync(id, ct), m);
            if (swaps.Count == 0) return "Everything is already the newest version.";
            while (needs.TryDequeue(out var project))
                if (await Modrinth.LatestVersionAsync(project, s.Config.McVersion, ServerTypes.Loaders(s.Config), ct) is { } v) await Get(v, null);
                else log.Report($"An update asks for {project}, which has no {s.Config.McVersion} version.");

            var said = await SafeChange.RunAsync(s, $"updating the {Word(s)}", "before-update", () => Apply(s, swaps), () => File.Delete(NoteFile(s)), log, ct);
            return $"{swaps.Count(x => x.Old != null)} updated. {said}";
        }
        finally
        {
            try { Directory.Delete(stage, true); } catch (IOException) { } // cleared by the next round
        }
    }

    /// <summary>Puts the staged files in place of the old ones, which are kept, and notes it for undo.</summary>
    internal static void Apply(ServerInstance s, List<Swap> swaps)
    {
        var kept = new Dictionary<string, string>();
        foreach (var x in swaps.Where(x => x.Old != null)) kept[x.Old!] = Path.GetFileName(Mods.Retire(s, x.Old!));
        foreach (var x in swaps) File.Move(Path.Combine(Stage(s), x.New), Path.Combine(Mods.ModsDir(s), x.New), true);
        Json.Write(NoteFile(s), new Done(DateTime.Now, swaps, kept));
    }

    /// <summary>The old versions again. The world stays as it is now.</summary>
    public static async Task<string> UndoAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        var last = Last(s) ?? throw new InvalidOperationException("That update can't be undone any more: its files were changed since.");
        return await SafeChange.RunAsync(s, $"putting the old {Word(s)} back", "before-update", () => TakeBack(s, last), null, log, ct);
    }

    internal static void TakeBack(ServerInstance s, Done last)
    {
        foreach (var x in last.Swaps) Mods.Retire(s, x.New);
        foreach (var x in last.Swaps.Where(x => x.Old != null)) File.Copy(Path.Combine(Removed(s), last.Kept[x.Old!]), Path.Combine(Mods.ModsDir(s), x.Old!), true);
        File.Delete(NoteFile(s));
    }

    static string Word(ServerInstance s) => ServerTypes.AddonDir(s.Config) == "plugins" ? "plugins" : "mods";
}

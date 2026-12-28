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

    public static async Task<string> UpdateAllAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default, ServerManager? mgr = null)
    {
        log.Report("Looking for newer versions…");
        var mods = Mods.List(s);
        var info = await Mods.LookupAsync(s, mods, ct);
        var have = info.Select(kv => (string?)kv.Value?["projectId"]).OfType<string>().ToHashSet();
        try
        {
            var newer = new List<(Mods.Installed, JsonObject)>();
            foreach (var m in mods)
                if ((string?)info[m.File]?["updateId"] is { } id) newer.Add((m, await Mods.VersionAsync(id, ct)));
            if (newer.Count == 0) return "Everything is already the newest version.";
            var swaps = await DownloadAsync(s, newer, have, s.Config.McVersion, log, ct);
            if (mgr != null && s.IsRunning) await OnACopyAsync(mgr, s, swaps, log, ct);
            var said = await SafeChange.RunAsync(s, $"updating the {Word(s)}", "before-update", () => Apply(s, swaps), () => File.Delete(NoteFile(s)), log, ct);
            return $"{swaps.Count(x => x.Old != null)} updated. {said}";
        }
        finally { ClearStage(s); }
    }

    /// <summary>
    /// While friends may be playing, a copy tries the update first: one that crashes never stops their server. Two
    /// servers need memory for two; without it the update is tested on the server itself, as when that is off.
    /// </summary>
    internal static async Task OnACopyAsync(ServerManager mgr, ServerInstance s, List<Swap> swaps, IProgress<string> log, CancellationToken ct)
    {
        if (FreeMb() < s.Config.RamMb + 1024)
        {
            log.Report("There isn't enough free memory to test on a copy first, so the server itself is the test.");
            return;
        }
        log.Report("Your server stays on while a copy tries the update.");
        await using var trial = await Trial.MakeAsync(mgr, s, log, ct);
        var mods = Mods.ModsDir(trial.Copy);
        foreach (var x in swaps.Where(x => x.Old != null)) File.Delete(Path.Combine(mods, x.Old!));
        foreach (var x in swaps) File.Copy(Path.Combine(Stage(s), x.New), Path.Combine(mods, x.New), true);
        log.Report("Starting the copy…");
        if (await trial.TryAsync(ct) != SafeChange.Outcome.Crashed) return;
        var why = CrashReport.Read(trial.Copy)?.Fixes.FirstOrDefault() is { } f ? $" {f.Name} {f.Why}." : "";
        throw new InvalidOperationException($"A copy of the server crashed with this update, so nothing was changed on yours.{why} To try it on the server itself, stop it and update again.");
    }

    internal static Func<long> FreeMb = () => SystemInfo.Memory().freeMb;

    /// <summary>Downloads these versions, and whatever they need that isn't there yet, next to the server's own files.</summary>
    /// <param name="have">Modrinth projects the server has; grows with what is added.</param>
    internal static async Task<List<Swap>> DownloadAsync(ServerInstance s, IEnumerable<(Mods.Installed old, JsonObject version)> newer, HashSet<string> have, string mc, IProgress<string> log, CancellationToken ct)
    {
        var stage = Stage(s);
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);
        var swaps = new List<Swap>();
        var needs = new Queue<string>();
        async Task Get(JsonObject version, Mods.Installed? old)
        {
            var file = await Mods.DownloadAsync(version, stage, ct);
            var name = old?.Name ?? (string?)version["name"] ?? file;
            swaps.Add(new(name, old?.File, old is { Enabled: false } ? file + ".disabled" : file, old?.Version, (string?)version["version_number"]));
            if (old is { Enabled: false }) Files.MoveOver(Path.Combine(stage, file), Path.Combine(stage, file + ".disabled"));
            foreach (var id in Needs(version))
                if (have.Add(id)) needs.Enqueue(id);
            log.Report(old == null ? $"Also needed: {file}" : $"Downloaded {name} {(string?)version["version_number"]}");
        }
        foreach (var (old, version) in newer) await Get(version, old);
        while (needs.TryDequeue(out var project))
            if (Hangar.Is(project))
            {
                if (!Mods.List(s).Any(m => m.Name.Equals(Hangar.Slug(project), StringComparison.OrdinalIgnoreCase))) log.Report($"An update asks for {Hangar.Slug(project)}. Add it from Hangar.");
            }
            else if (await Mods.LatestAsync(project, mc, ServerTypes.Loaders(s.Config), ct) is { } v) await Get(v, null);
            else log.Report($"An update asks for {project}, which has no {mc} version.");
        return swaps;
    }

    /// <summary>The Modrinth projects a version can't run without.</summary>
    internal static IEnumerable<string> Needs(JsonObject version) => ((version["dependencies"] as JsonArray)?.OfType<JsonObject>() ?? [])
        .Where(d => (string?)d["dependency_type"] == "required").Select(d => (string?)d["project_id"]).OfType<string>();

    internal static void ClearStage(ServerInstance s)
    {
        Files.TryDeleteFolder(Stage(s)); // or the next round does
    }

    /// <summary>After this there's nothing to undo: the old files don't fit the server any more.</summary>
    internal static void Forget(ServerInstance s) => File.Delete(NoteFile(s));
    internal static byte[]? ReadNote(ServerInstance s) => File.Exists(NoteFile(s)) ? File.ReadAllBytes(NoteFile(s)) : null;
    internal static void WriteNote(ServerInstance s, byte[] note) => File.WriteAllBytes(NoteFile(s), note);

    /// <summary>Puts the staged files in place of the old ones, which are kept, and notes it for undo.</summary>
    internal static void Apply(ServerInstance s, List<Swap> swaps)
    {
        var kept = new Dictionary<string, string>();
        foreach (var x in swaps.Where(x => x.Old != null)) kept[x.Old!] = Path.GetFileName(Mods.Retire(s, x.Old!));
        foreach (var x in swaps) Files.MoveOver(Path.Combine(Stage(s), x.New), Path.Combine(Mods.ModsDir(s), x.New));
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

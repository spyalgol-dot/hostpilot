using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Another Minecraft version on a server that already exists: a new server program and the matching mods, with a backup
/// and everything back to how it was when it doesn't start (<see cref="SafeChange"/>). Worlds only go forward: Minecraft
/// turns a world into the new version's and can't turn it back.
/// </summary>
public static class VersionChange
{
    /// <param name="Oldest">The version the world was last saved with. Older ones can't read it.</param>
    /// <param name="Why">Why this server's version can't be changed here; then <paramref name="Versions"/> is empty.</param>
    public sealed record Choices(string Now, string Type, string? Oldest, List<string> Versions, string? Why);

    /// <param name="State">"new" (another file for that version), "same" (this file fits it too), "missing" (no version for it yet) or "unknown" (not on Modrinth).</param>
    /// <param name="Needs">What it can't run without and that has no version either.</param>
    /// <param name="Off">Whether HostPilot would switch it off.</param>
    public sealed record Addon(string File, string Name, bool Enabled, string State, string? Version, string? Needs, bool Off);

    static string Old(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "old-program");
    static string New(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "new-program");

    static string? WhyNot(ServerInstance s) =>
        !s.IsMinecraft ? "Only a Minecraft server has a Minecraft version."
        : ServerTypes.Find(s.Config.Loader) == null ? $"HostPilot doesn't know how to download {(s.Config.Loader.Length > 0 ? s.Config.Loader : "this kind of")} servers. Swap its files by hand on the Files page."
        : s.Shared != null ? "This server shares its world with friends, and all of you need the same version. Stop sharing it first, change the version, then share it again."
        : null;

    /// <summary>The oldest version that can open the world, or null when there is no world yet.</summary>
    internal static string? Oldest(ServerInstance s)
    {
        if (!File.Exists(Path.Combine(s.WorldDir, "level.dat"))) return null;
        var world = LevelDat.Read(s.WorldDir);
        return world is { McVersion: { Length: > 0 } v, Snapshot: false } ? v : s.Config.McVersion;
    }

    /// <summary>Newest first. The version it has now is among them for the types with builds of their own: that fetches the newest build.</summary>
    internal static List<string> Offer(IEnumerable<string> all, string now, string? oldest, string type) => all
        .Where(v => (oldest == null || ServerTypes.Compare(v, oldest) >= 0) && (v != now || type != "vanilla")).ToList();

    public static async Task<Choices> LookAsync(ServerInstance s, CancellationToken ct = default)
    {
        var type = ServerTypes.Find(s.Config.Loader)?.Name ?? s.Config.Loader;
        if (WhyNot(s) is { } why) return new(s.Config.McVersion, type, null, [], why);
        var oldest = Oldest(s);
        return new(s.Config.McVersion, type, oldest, Offer(await ServerTypes.VersionsAsync(s.Config.Loader, ct), s.Config.McVersion, oldest, s.Config.Loader), null);
    }

    static List<Mods.Installed> Addons(ServerInstance s) =>
        Mods.List(s).Where(m => !m.File.StartsWith("hostpilot-link-", StringComparison.OrdinalIgnoreCase)).ToList(); // HostPilot brings its own

    /// <summary>What happens to each mod or plugin on that version.</summary>
    public static async Task<List<Addon>> AddonsAsync(ServerInstance s, string mc, CancellationToken ct = default)
    {
        var mods = Addons(s);
        if (mods.Count == 0 || mc == s.Config.McVersion) return [];
        var (current, latest) = await Mods.VersionsOfAsync(s, mods, mc, ct);
        return Decide(mods, current, latest, mc, ServerTypes.AddonDir(s.Config) == "plugins");
    }

    internal static List<Addon> Decide(List<Mods.Installed> mods, JsonObject current, JsonObject latest, string mc, bool plugins)
    {
        var list = new List<(Addon addon, string? project, List<string> needs)>();
        foreach (var m in mods)
        {
            var now = current[m.Sha1] as JsonObject;
            var next = now == null ? null : latest[m.Sha1] as JsonObject;
            var fits = now != null && ((now["game_versions"] as JsonArray)?.Any(v => (string?)v == mc) == true);
            var state = now == null ? "unknown" : next != null && (string?)next["id"] != (string?)now["id"] ? "new" : next != null || fits ? "same" : "missing";
            list.Add((new(m.File, m.Name, m.Enabled, state, state == "new" ? (string?)next!["version_number"] : m.Version, null, false),
                (string?)now?["project_id"], state is "new" or "same" ? ModUpdates.Needs(next ?? now!).ToList() : []));
        }
        // A mod whose library has no version yet can't run either, and so on up the chain.
        for (var again = true; again;)
        {
            again = false;
            for (var i = 0; i < list.Count; i++)
            {
                var (a, project, needs) = list[i];
                if (a.State is "missing" or "unknown") continue;
                if (list.FirstOrDefault(x => x.addon.State == "missing" && x.project != null && needs.Contains(x.project)).addon is not { } without) continue;
                list[i] = (a with { State = "missing", Version = null, Needs = without.Name }, project, needs);
                again = true;
            }
        }
        // Mods are built for one version and stop the whole server on another. Plugins mostly just go on working.
        return list.Select(x => x.addon with { Off = x.addon.Enabled && !plugins && (x.addon.State is "missing" or "unknown") }).ToList();
    }

    /// <param name="off">Files to switch off; null leaves it to HostPilot (<see cref="Addon.Off"/>).</param>
    public static async Task<string> RunAsync(ServerInstance s, string mc, List<string>? off, IProgress<string> log, CancellationToken ct = default)
    {
        if (WhyNot(s) is { } why) throw new InvalidOperationException(why);
        var type = ServerTypes.Get(s.Config.Loader);
        var (was, oldest) = (s.Config.McVersion, Oldest(s));
        if (!(await ServerTypes.VersionsAsync(type.Id, ct)).Contains(mc)) throw new InvalidOperationException($"{type.Name} has no Minecraft {mc}. Pick another version.");
        if (oldest != null && ServerTypes.Compare(mc, oldest) < 0)
            throw new InvalidOperationException($"This world was last played on Minecraft {oldest}, and an older version can't open it. To go back, restore a backup from before the change first.");

        var stage = New(s);
        Clean(s);
        Directory.CreateDirectory(stage);
        try
        {
            var swaps = new List<ModUpdates.Swap>();
            var addons = new List<Addon>();
            if (mc != was && Addons(s) is { Count: > 0 } mods)
            {
                log.Report("Looking for versions of your mods and plugins…");
                var (current, latest) = await Mods.VersionsOfAsync(s, mods, mc, ct);
                addons = Decide(mods, current, latest, mc, type.HasPlugins);
                var newer = mods.Zip(addons).Where(x => x.Second.State == "new").Select(x => (x.First, (JsonObject)latest[x.First.Sha1]!)).ToList();
                var have = current.Select(kv => (string?)kv.Value?["project_id"]).OfType<string>().ToHashSet();
                if (newer.Count > 0) swaps = await ModUpdates.DownloadAsync(s, newer, have, mc, log, ct);
            }
            var installed = await ServerTypes.InstallAsync(type.Id, mc, null, stage, log, ct);
            var switchOff = addons.Where(a => a.Enabled && a.State != "new" && (off?.Contains(a.File) ?? a.Off)).Select(a => a.File).ToList();

            var said = await SwapAsync(s, mc, installed, swaps, switchOff, log, ct);
            var what = mc == was ? $"The newest build of {type.Name} for Minecraft {mc} is in." : $"It's on Minecraft {mc} now.";
            if (swaps.Count(x => x.Old != null) is > 0 and var n) what += $" {n} {(type.HasPlugins ? "plugin" : "mod")}{(n == 1 ? "" : "s")} updated.";
            if (switchOff.Count > 0) what += $" Switched off: {string.Join(", ", addons.Where(a => switchOff.Contains(a.File)).Select(a => a.Name))}.";
            return $"{what} {said}";
        }
        finally
        {
            ModUpdates.ClearStage(s);
            Clean(s);
        }
    }

    /// <summary>The quick part, with everything downloaded: swap, try, and swap back when it crashes.</summary>
    internal static async Task<string> SwapAsync(ServerInstance s, string mc, ServerTypes.Installed installed, List<ModUpdates.Swap> swaps, List<string> switchOff, IProgress<string> log, CancellationToken ct)
    {
        var c = s.Config;
        var before = (c.McVersion, c.LoaderVersion, c.LaunchArgs, c.JavaPath);
        var sameJava = c.JavaPath == null || await Versions.JavaMajorAsync(mc, ct) == await Versions.JavaMajorAsync(c.McVersion, ct);
        var (added, moved) = (new List<string>(), new List<string>());
        byte[]? undo = null;
        return await SafeChange.RunAsync(s, "changing the Minecraft version", "before-version", () =>
        {
            Directory.CreateDirectory(Old(s));
            foreach (var item in Directory.GetFileSystemEntries(New(s)))
            {
                var name = Path.GetFileName(item);
                var here = Path.Combine(s.Dir, name);
                // The host's own Java options; the installer would put an empty file there.
                if (name == "user_jvm_args.txt" && File.Exists(here)) continue;
                if (Path.Exists(here))
                {
                    Directory.Move(here, Path.Combine(Old(s), name));
                    moved.Add(name);
                }
                Directory.Move(item, here);
                added.Add(name);
            }
            s.UpdateConfig(x =>
            {
                (x.McVersion, x.LoaderVersion, x.LaunchArgs) = (mc, installed.Version, installed.LaunchArgs);
                if (!sameJava) x.JavaPath = null; // the Java picked by hand was for the old version
            });
            if (mc == before.McVersion) return;
            undo = ModUpdates.ReadNote(s);
            if (swaps.Count > 0) ModUpdates.Apply(s, swaps);
            ModUpdates.Forget(s);
            foreach (var file in switchOff) Mods.SetEnabled(s, file, false);
            // HostPilot's own mod is made for one version; the next start brings the right one if there is one.
            var mods = Path.Combine(s.Dir, "mods");
            if (Directory.Exists(mods))
                foreach (var link in Directory.GetFiles(mods, "hostpilot-link-*.jar")) File.Delete(link);
        }, () =>
        {
            foreach (var name in added)
            {
                var here = Path.Combine(s.Dir, name);
                if (Directory.Exists(here)) Directory.Delete(here, true);
                else File.Delete(here);
            }
            foreach (var name in moved) Directory.Move(Path.Combine(Old(s), name), Path.Combine(s.Dir, name));
            s.UpdateConfig(x => (x.McVersion, x.LoaderVersion, x.LaunchArgs, x.JavaPath) = before);
            if (undo != null) ModUpdates.WriteNote(s, undo);
        }, log, ct);
    }

    static void Clean(ServerInstance s)
    {
        foreach (var dir in new[] { New(s), Old(s) })
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the next change clears it
    }
}

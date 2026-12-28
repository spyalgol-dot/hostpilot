using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// "Which mod is it?": starts a test copy (<see cref="Trial"/>) with half of the mods, then half of the half that
/// crashes, and so on. A hundred mods take about ten starts. The real server isn't touched until the host switches the
/// culprit off.
/// </summary>
public static class ModHunt
{
    /// <summary>One switched-on jar: the ids it brings (its own and those packed inside it) and the ids it can't run without.</summary>
    internal sealed record Part(string File, string Name, HashSet<string> Gives, HashSet<string> Needs);

    /// <summary>One mod to switch off, and the mods that need it and go off with it.</summary>
    public sealed record Suspect(string File, string Name, List<string> Also);
    /// <summary>What was found, at <see cref="Suspects"/>: one mod, or two that only crash together.</summary>
    public sealed record Finding(List<Suspect> Suspects);
    /// <param name="Fixed">The copy started without the first suspect of every finding.</param>
    public sealed record Result(DateTime Time, int Tries, bool Fixed, List<Finding> Findings, string? Said);

    static readonly ConcurrentDictionary<string, CancellationTokenSource> On = new();
    static readonly ConcurrentDictionary<string, Result> Results = new();
    const int Most = 3;

    public static bool Running(ServerInstance s) => On.ContainsKey(s.Id);
    public static void Stop(ServerInstance s) { if (On.TryGetValue(s.Id, out var c)) c.Cancel(); }

    /// <summary>The last search, as long as the mods it names are still there and on.</summary>
    public static Result? Last(ServerInstance s) => Results.GetValueOrDefault(s.Id) is { } r
        && r.Findings.SelectMany(f => f.Suspects).All(x => File.Exists(Path.Combine(Mods.ModsDir(s), x.File))) ? r : null;

    public static async Task<string> RunAsync(ServerManager mgr, ServerInstance s, IProgress<string> log)
    {
        using var stop = new CancellationTokenSource();
        if (!On.TryAdd(s.Id, stop)) throw new InvalidOperationException("HostPilot is already looking for it.");
        try
        {
            Results.TryRemove(s.Id, out _);
            var parts = Order(await Task.Run(() => Read(s)));
            if (parts.Count < 2) throw new InvalidOperationException("There have to be at least two mods that are switched on.");
            await using var trial = await Trial.MakeAsync(mgr, s, log, stop.Token);
            var tries = 0;
            async Task<bool> Crashes(IReadOnlyCollection<Part> on)
            {
                stop.Token.ThrowIfCancellationRequested();
                log.Report($"Start {++tries}: {on.Count} of {parts.Count} on…");
                foreach (var p in parts)
                {
                    var file = Path.Combine(Mods.ModsDir(trial.Copy), p.File);
                    if (on.Contains(p) && !File.Exists(file)) File.Move(file + ".disabled", file);
                    else if (!on.Contains(p) && File.Exists(file)) File.Move(file, file + ".disabled");
                }
                switch (await trial.TryAsync(stop.Token))
                {
                    case SafeChange.Outcome.Crashed: log.Report("  It crashed."); return true;
                    case SafeChange.Outcome.Works: log.Report("  It started."); return false;
                    case SafeChange.Outcome.Slow: throw new InvalidOperationException("The test copy takes longer than 15 minutes to start, so this can't be tested by halves.");
                    default: throw new InvalidOperationException($"The test copy couldn't start: {trial.Copy.Error ?? "HostPilot was busy with it."}");
                }
            }
            var (found, works, why) = await SearchAsync(parts, Crashes);
            var said = why ?? $"Found it: {string.Join(", ", found.Select(f => string.Join(" + ", f.Suspects.Select(x => x.Name))))}.";
            Results[s.Id] = new(DateTime.Now, tries, works, found, why);
            log.Report(said);
            return said;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return "Stopped. Nothing was changed."; }
        finally { On.TryRemove(s.Id, out _); }
    }

    /// <summary>Switches found mods off, with the ones that need them. Only files the search named.</summary>
    public static void SwitchOff(ServerInstance s, IReadOnlyCollection<string> files)
    {
        var known = (Last(s) ?? throw new InvalidOperationException("The mods changed since the search. Look again.")).Findings.SelectMany(f => f.Suspects).Select(x => x.File).ToHashSet();
        if (files.Count == 0 || !files.All(known.Contains)) throw new InvalidOperationException("The search didn't name that mod.");
        var parts = Order(Read(s));
        var stay = parts;
        foreach (var f in files) if (stay.FirstOrDefault(p => p.File == f) is { } bad) stay = Without(stay, bad);
        foreach (var p in parts.Except(stay)) Mods.SetEnabled(s, p.File, false);
        Results.TryRemove(s.Id, out _);
    }

    // ---------- the search ----------

    /// <summary>
    /// <paramref name="parts"/> come with what a mod needs before it, so any first part of the list can run by itself:
    /// the shortest one that crashes ends with a culprit. If that one is fine alone, the same search finds its partner.
    /// </summary>
    internal static async Task<(List<Finding> found, bool works, string? why)> SearchAsync(List<Part> parts, Func<IReadOnlyCollection<Part>, Task<bool>> crashes)
    {
        var known = new Dictionary<string, bool>();
        async Task<bool> Bad(IReadOnlyCollection<Part> on)
        {
            var key = string.Join('\n', on.Select(p => p.File).Order(StringComparer.Ordinal));
            return known.TryGetValue(key, out var k) ? k : known[key] = await crashes(on);
        }
        // The shortest start of `list`, put after `first`, that crashes. All of it does, none of it doesn't.
        async Task<int> Shortest(List<Part> first, List<Part> list)
        {
            var (fine, bad) = (0, list.Count);
            while (bad - fine > 1)
            {
                var half = (fine + bad) / 2;
                if (await Bad([.. first, .. list[..half]])) bad = half;
                else fine = half;
            }
            return bad;
        }

        if (!await Bad(parts)) return ([], true, "All of them start together on a new world. So it's something in your world, or something that only happens while playing: a backup from before the crash is the safest way back.");
        if (await Bad([])) return ([], false, "The copy crashes even with all of them switched off, so none of them is the cause. The crash report says more.");
        var found = new List<Finding>();
        var left = parts;
        while (true)
        {
            var upTo = left[..await Shortest([], left)];
            var bad = upTo[^1];
            var own = With(upTo, bad);
            Part? partner = null;
            if (own.Count < upTo.Count && !await Bad(own))
            {
                var others = upTo.Except(own).ToList();
                partner = others[await Shortest(own, others) - 1];
            }
            var from = left;
            Suspect Of(Part p) => new(p.File, p.Name, from.Except(Without(from, p)).Where(x => x != p).Select(x => x.Name).ToList());
            found.Add(new(partner == null ? [Of(bad)] : [Of(bad), Of(partner)]));
            left = Without(left, bad);
            var again = left.Count > 0 && await Bad(left);
            if (!again) return (found, true, null);
            if (found.Count == Most) return (found, false, null);
        }
    }

    /// <summary>What a mod needs comes before it; otherwise by name.</summary>
    internal static List<Part> Order(IEnumerable<Part> parts)
    {
        var all = parts.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.File, StringComparer.Ordinal).ToList();
        var (list, seen) = (new List<Part>(), new HashSet<Part>());
        void Add(Part p)
        {
            if (!seen.Add(p)) return;
            foreach (var n in all.Where(x => x != p && x.Gives.Overlaps(p.Needs))) Add(n);
            list.Add(p);
        }
        foreach (var p in all) Add(p);
        return list;
    }

    /// <summary>This mod and everything it needs, in the same order.</summary>
    static List<Part> With(List<Part> list, Part one)
    {
        var on = new HashSet<Part> { one };
        while (list.Where(p => !on.Contains(p) && on.Any(o => p.Gives.Overlaps(o.Needs))).ToList() is { Count: > 0 } more) on.UnionWith(more);
        return list.Where(on.Contains).ToList();
    }

    /// <summary>The list without this mod and without what can't run when it's gone.</summary>
    internal static List<Part> Without(List<Part> list, Part one)
    {
        var off = new HashSet<Part> { one };
        while (true)
        {
            var on = list.Where(p => !off.Contains(p)).ToList();
            var gone = off.SelectMany(p => p.Gives).Where(id => !on.Any(p => p.Gives.Contains(id))).ToHashSet();
            var more = on.Where(p => p.Needs.Overlaps(gone)).ToList();
            if (more.Count == 0) return on;
            off.UnionWith(more);
        }
    }

    // ---------- what each jar says it needs ----------

    /// <summary>Always there, or not a mod: nothing to look for.</summary>
    static readonly HashSet<string> Loader = new(StringComparer.OrdinalIgnoreCase) { "minecraft", "java", "fabricloader", "fabric-loader", "quilt_loader", "forge", "neoforge" };

    internal static List<Part> Read(ServerInstance s)
    {
        var plugins = ServerTypes.AddonDir(s.Config) == "plugins";
        return Mods.List(s).Where(m => m.Enabled).Select(m =>
        {
            var (gives, needs) = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            if (m.Id != null) gives.Add(m.Id);
            try
            {
                using var zip = ZipFile.OpenRead(Path.Combine(Mods.ModsDir(s), m.File));
                if (plugins) Plugin(zip, needs);
                else Look(zip, gives, needs, 0);
            }
            catch (Exception e) when (e is InvalidDataException or IOException) { }
            needs.ExceptWith(gives);
            needs.ExceptWith(Loader);
            return new Part(m.File, m.Name, gives, needs);
        }).ToList();
    }

    static void Look(ZipArchive zip, HashSet<string> gives, HashSet<string> needs, int deep)
    {
        if (Mods.Text(zip, "fabric.mod.json") is { } fabric && Object(fabric) is { } f)
        {
            Ids(f["id"], gives);
            Ids(f["provides"], gives);
            if (f["depends"] is JsonObject d) needs.UnionWith(d.Select(x => x.Key));
        }
        if (Mods.Text(zip, "quilt.mod.json") is { } quilt && Object(quilt)?["quilt_loader"] is JsonObject q)
        {
            Ids(q["id"], gives);
            Ids(q["provides"], gives);
            Ids(q["depends"], needs);
        }
        if ((Mods.Text(zip, "META-INF/neoforge.mods.toml") ?? Mods.Text(zip, "META-INF/mods.toml")) is { } toml) Toml(toml, gives, needs);
        if (deep == 2) return;
        // Mods bring small libraries packed inside them, and others count on those.
        foreach (var e in zip.Entries.Where(e => e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && e.FullName.StartsWith("META-INF/", StringComparison.Ordinal)).Take(200))
        {
            if (ItemPacks.Bytes(e, 16 << 20) is not { } bytes) continue;
            try
            {
                using var inner = new ZipArchive(new MemoryStream(bytes));
                Look(inner, gives, needs, deep + 1);
            }
            catch (InvalidDataException) { }
        }
    }

    static JsonObject? Object(string text)
    {
        try { return JsonNode.Parse(text, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    /// <summary>"id", ["id", …] or [{"id": …}, …].</summary>
    static void Ids(JsonNode? from, HashSet<string> to)
    {
        foreach (var n in from is JsonArray many ? many.ToList() : [from])
            if ((n is JsonObject { } o ? o["optional"]?.ToString() == "true" ? null : o["id"] : n) is JsonValue v && v.TryGetValue(out string? id)) to.Add(id);
    }

    /// <summary>Forge's list of [[mods]] and [[dependencies.x]] blocks.</summary>
    internal static void Toml(string toml, HashSet<string> gives, HashSet<string> needs)
    {
        foreach (var block in ("\n" + toml).Split("\n[[")[1..])
        {
            string? Value(string key) => Regex.Match(block, $@"^\s*{key}\s*=\s*[""']?([\w.-]+)", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : null;
            if (Value("modId") is not { } id) continue;
            if (block.StartsWith("mods]]", StringComparison.Ordinal)) gives.Add(id);
            else if (block.StartsWith("dependencies", StringComparison.Ordinal) && Value("mandatory") != "false" && Value("type") is null or "required") needs.Add(id);
        }
    }

    /// <summary>The "depend:" of a plugin.yml, as [A, B] or one per line.</summary>
    static void Plugin(ZipArchive zip, HashSet<string> needs)
    {
        if (Mods.Text(zip, "plugin.yml") is not { } yml || Regex.Match(yml, @"^depend:[ \t]*(?:\[(?<in>[^\]]*)\]|(?<in>(?:\r?\n[ \t]*-[^\n]*)+))", RegexOptions.Multiline) is not { Success: true } m) return;
        needs.UnionWith(Regex.Matches(m.Groups["in"].Value, @"[\w.-]*\w[\w.-]*").Select(x => x.Value));
    }
}

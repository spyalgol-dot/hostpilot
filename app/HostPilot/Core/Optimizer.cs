namespace HostPilot.Core;

/// <summary>The "make it fast" mod set: server-side only, vanilla-behaving, all with 26.3 builds on Modrinth.</summary>
public static class Optimizer
{
    /// <summary>Modrinth slug → what it does (shown in the log). Moonrise is left out on purpose: it conflicts with C2ME.</summary>
    public static readonly (string Slug, string Why)[] Mods =
    [
        ("lithium", "general game-logic speedups"),
        ("c2me-fabric", "faster chunk loading and generation on all CPU cores"),
        ("ferrite-core", "less memory"),
        ("scalablelux", "faster lighting"),
        ("krypton", "lighter networking"),
        ("spark", "lag profiler"),
        ("chunky", "pre-generate the world ahead of players"),
    ];

    /// <summary>The ones that also exist for NeoForge and Forge. Big modpacks bring their own; this is for fresh servers.</summary>
    static readonly string[] OnForge = ["lithium", "ferrite-core", "scalablelux", "spark", "chunky"];

    public static async Task InstallAsync(string mc, string loader, string modsDir, IProgress<string> log, CancellationToken ct = default)
    {
        if (loader == "fabric" && !Directory.GetFiles(modsDir, "fabric-api*.jar").Any())
            await Try("fabric-api", "needed by most mods");
        foreach (var (slug, why) in Mods.Where(m => loader == "fabric" || OnForge.Contains(m.Slug))) await Try(slug, why);

        async Task Try(string slug, string why)
        {
            try
            {
                var file = await Modrinth.InstallLatestAsync(slug, mc, loader, modsDir, ct);
                log.Report($"Added {file} ({why}).");
            }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                log.Report($"Skipped {slug}: {e.Message}");
            }
        }
    }

    /// <summary>
    /// The two that help every world, clash with nothing and change nothing players see, where this server lacks them.
    /// Forge and NeoForge packs often bring their own take on Lithium, so those keep what they have.
    /// </summary>
    public static List<string> Missing(ServerInstance s)
    {
        if (ServerTypes.AddonDir(s.Config) != "mods" || s.Config.Loader != "fabric") return [];
        var dir = Path.Combine(s.Dir, "mods");
        var have = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.jar").Select(f => Path.GetFileName(f).ToLowerInvariant()).ToList() : [];
        return new[] { ("lithium", "lithium"), ("ferrite-core", "ferritecore") }
            .Where(m => !have.Any(h => h.StartsWith(m.Item1) || h.StartsWith(m.Item2))).Select(m => m.Item1).ToList();
    }

    public static async Task<string> AddMissingAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        var dir = Path.Combine(s.Dir, "mods");
        Directory.CreateDirectory(dir);
        var added = new List<string>();
        foreach (var slug in Missing(s))
            try
            {
                added.Add(await Modrinth.InstallLatestAsync(slug, s.Config.McVersion, "fabric", dir, ct));
                log.Report($"Added {added[^1]}.");
            }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException && !ct.IsCancellationRequested) { log.Report($"Skipped {slug}: {e.Message}"); } // none for this version yet
        if (added.Count == 0) throw new InvalidOperationException($"There are no speed-up mods for Minecraft {s.Config.McVersion} yet.");
        return dir;
    }

    /// <summary>
    /// "Smooth over a relay": a relay (Tailscale's DERP) carries every byte over one TCP stream, so a burst of chunk
    /// data delays everything behind it, the stutter friends feel. Less data per player means smaller bursts.
    /// Only ever lowers settings; returns what changed. Takes effect after a restart.
    /// </summary>
    public static async Task<List<string>> RelayTuneAsync(ServerInstance s, CancellationToken ct = default)
    {
        var changed = new List<string>();
        var props = s.Props();
        void AtMost(string key, int max, string why)
        {
            if (props.GetInt(key, int.MaxValue) <= max) return;
            props.Set(key, max.ToString());
            changed.Add($"{key} → {max} ({why})");
        }
        AtMost("view-distance", 8, "about a third less chunk data when friends move");
        AtMost("simulation-distance", 6, "less work per tick");
        AtMost("entity-broadcast-range-percentage", 80, "fewer far-away mob updates");
        // Compression: -1 (off) or a huge threshold sends raw packets, which a relay feels most.
        if (props.GetInt("network-compression-threshold", 256) is < 0 or > 512)
        {
            props.Set("network-compression-threshold", "256");
            changed.Add("network-compression-threshold → 256 (compress bigger packets)");
        }
        if (changed.Count > 0) props.Save(Path.Combine(s.Dir, "server.properties"));

        var mods = Path.Combine(s.Dir, "mods");
        if (s.Config.Loader == "fabric" && Directory.Exists(mods) && !Directory.GetFiles(mods, "krypton*.jar").Any())
        {
            try { changed.Add($"Added {await Modrinth.InstallLatestAsync("krypton", s.Config.McVersion, "fabric", mods, ct)} (lighter, batched networking)"); }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException && !ct.IsCancellationRequested) { changed.Add($"Couldn't add Krypton: {e.Message}"); }
        }
        s.Push();
        return changed;
    }
}

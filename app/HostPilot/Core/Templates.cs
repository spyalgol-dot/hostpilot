using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Ready-made servers: one click for a server that's already set up for how you want to play. Each is a server type,
/// add-ons and data packs from Modrinth, HostPilot scripts and game settings. An add-on with no version for the chosen
/// Minecraft yet is left out and named, so a new Minecraft version never stops a server from being made.
/// </summary>
public static class Templates
{
    /// <summary>A mod, plugin or data pack, by its Modrinth name.</summary>
    public sealed record Part(string Slug, string Name, string Why, bool DataPack = false);

    /// <param name="Pack">A Modrinth modpack instead of a type and add-ons.</param>
    public sealed record Template(string Id, string Name, string About, string Icon, string Loader, Part[] Parts, (string key, string value)[] Settings,
        string[] Scripts, int SleepAfterMinutes = 0, string? Pack = null, string? Note = null, int RamMb = 4096);

    static readonly Part Homes = new("essential-commands", "Essential Commands", "/home, /tpa, /spawn and /warp");
    static readonly Part Graves = new("universal-graves", "Universal Graves", "your things wait in a grave where you died");

    public static readonly Template[] All =
    [
        new("survival", "Friends' survival", "Normal survival with homes, teleporting to friends, and a grave that keeps your things when you die.", "players", "fabric",
            [Homes, Graves], [("difficulty", "normal"), ("spawn-protection", "0")], ["welcome"], 15),
        new("adventure", "Big adventure", "Survival in a far more beautiful world, with new towns, taverns and dungeons to find.", "world", "fabric",
            [
                Homes, Graves,
                new("terralith", "Terralith", "nearly 100 new kinds of land", true),
                new("structory", "Structory", "ruins and small places to find", true),
                new("dungeons-and-taverns", "Dungeons and Taverns", "new dungeons, towns and loot", true),
            ],
            [("difficulty", "normal"), ("spawn-protection", "0")], ["welcome"], 15, RamMb: 6144),
        new("hardcore", "Hardcore", "One life each, on hard. Dead players can only watch.", "skull", "fabric",
            [], [("hardcore", "true"), ("difficulty", "hard"), ("spawn-protection", "0")], ["welcome"], 15),
        new("creative", "Creative building", "A flat world in creative mode, with WorldEdit for big builds.", "sparkle", "fabric",
            [new("worldedit", "WorldEdit", "copy, paste and fill big areas"), Homes],
            [("gamemode", "creative"), ("force-gamemode", "true"), ("difficulty", "peaceful"), ("level-type", "minecraft:flat"), ("allow-flight", "true"), ("spawn-protection", "0")], [], 15),
        new("party", "Party games", "Death swap, an item race and manhunt, started from the chat. Nothing to install for anyone.", "play", "fabric",
            [], [("difficulty", "normal"), ("spawn-protection", "0"), ("allow-flight", "true")], ["death-swap", "item-race", "manhunt"], 15,
            Note: "Type !deathswap, !itemrace or !manhunt in the chat to start a round."),
        new("community", "Community server", "For more people than your friends: land claims, ranks, and a record of who broke what.", "shield", "paper",
            [
                new("essentialsx", "EssentialsX", "homes, warps, kits and moderation"),
                new("luckperms", "LuckPerms", "ranks and permissions"),
                new("griefprevention", "GriefPrevention", "players claim land with a golden shovel"),
                new("coreprotect", "CoreProtect", "who broke or took what, and undo"),
                new("worldedit", "WorldEdit", "build spawn quickly"),
            ],
            [("difficulty", "normal"), ("spawn-protection", "16")], []),
        new("cobblemon", "Cobblemon", "Catch, train and battle creatures together. The official Cobblemon modpack.", "sparkle", "fabric",
            [], [], [], 15, Pack: "cobblemon-fabric", Note: "Friends install the same pack from Modrinth to join.", RamMb: 6144),
    ];

    public static Template Get(string? id) => All.FirstOrDefault(t => t.Id == id) ?? throw new InvalidOperationException("Pick one of the ready-made servers.");

    /// <summary>What each Minecraft version still lacks, and the newest version that lacks the least.</summary>
    public sealed record FitResult(string? Best, Dictionary<string, List<string>> Missing);

    /// <summary>Picks the version to suggest. Versions come newest first; an add-on Modrinth didn't answer for counts as there.</summary>
    internal static FitResult Fit(IReadOnlyList<string> versions, IEnumerable<(string name, HashSet<string>? runsOn)> parts)
    {
        var all = parts.ToList();
        var missing = versions.ToDictionary(v => v, v => all.Where(p => p.runsOn != null && !p.runsOn.Contains(v)).Select(p => p.name).ToList());
        return new(versions.OrderBy(v => missing[v].Count).FirstOrDefault(), missing); // a stable sort: the newest of equals
    }

    public static async Task<FitResult> FitAsync(string id, CancellationToken ct = default)
    {
        var t = Get(id);
        var versions = await ServerTypes.VersionsAsync(t.Loader, ct);
        var parts = await Task.WhenAll(t.Parts.Select(async p =>
        {
            try
            {
                var loaders = p.DataPack ? ["datapack"] : ServerTypes.Get(t.Loader).ModrinthLoaders;
                return (p.Name, (HashSet<string>?)await Modrinth.GameVersionsAsync(p.Slug, loaders, ct));
            }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { return (p.Name, null); }
        }));
        return Fit(versions, parts);
    }

    /// <summary>Game settings for a fresh server's server.properties.</summary>
    public static void Apply(Template t, PropertiesFile props)
    {
        foreach (var (key, value) in t.Settings) props.Set(key, value);
    }

    /// <summary>Puts the add-ons, data packs and scripts into a server that was just made. What can't be had is skipped and named.</summary>
    public static async Task FillAsync(ServerInstance s, Template t, IProgress<string> log, CancellationToken ct = default)
    {
        var skipped = new List<string>();
        foreach (var p in t.Parts)
            try
            {
                if (p.DataPack) await Packs.InstallAsync(s, p.Slug, log, ct);
                else await Mods.InstallAsync(s, p.Slug, log, ct);
                log.Report($"{p.Name}: {p.Why}.");
            }
            catch (InvalidOperationException) when (Already(s, p)) { /* another add-on brought it along */ }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException or UnauthorizedAccessException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                skipped.Add(p.Name);
                log.Report($"Left out {p.Name}: {e.Message}");
            }
        foreach (var script in t.Scripts.Select(id => ScriptTemplates.All.First(x => x.Id == id)))
        {
            var dir = Path.Combine(s.Dir, "hostpilot-scripts");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, script.Id + ".js");
            if (!File.Exists(file)) File.WriteAllText(file, script.Code);
        }
        s.Config.SleepAfterMinutes = t.SleepAfterMinutes;
        s.Config.Save(s.Dir);
        if (skipped.Count > 0) log.Report($"Not out for Minecraft {s.Config.McVersion} yet: {string.Join(", ", skipped)}. You can add {(skipped.Count == 1 ? "it" : "them")} later under {(t.Loader == "paper" ? "Plugins" : "Mods")}.");
        if (t.Note != null) log.Report(t.Note);
    }

    static bool Already(ServerInstance s, Part p) => !p.DataPack && Mods.List(s).Any(m => m.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
}

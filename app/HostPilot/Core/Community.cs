namespace HostPilot.Core;

/// <summary>
/// Add-ons for servers with more than a few friends on them: a history of who broke what, land that only its owner can
/// change, and powers for ranks. HostPilot picks the right one for the kind of server and installs it.
/// </summary>
public static class Community
{
    public const string History = "history", Claims = "claims", Powers = "powers";

    /// <param name="Slugs">Modrinth names per kind of server, installed in this order.</param>
    /// <param name="Ids">What the jars call themselves, in the same order.</param>
    /// <param name="Use">How players use it, per kind of server.</param>
    public sealed record Addon(string Id, string Name, string About, Dictionary<string, string[]> Slugs, Dictionary<string, string[]> Ids, Dictionary<string, string> Use);

    static Dictionary<string, T> On<T>(params (string loaders, T value)[] per) =>
        per.SelectMany(p => p.loaders.Split(' ').Select(l => (l, p.value))).ToDictionary(p => p.l, p => p.value);

    const string Shovel = "Players get it by themselves with a golden shovel: right-click two opposite corners. A first chest placed on new ground also claims a little around it. /trust lets a friend build there.";
    const string Hoe = "Players right-click two opposite corners with a golden hoe. /flan menu opens their claim's settings, and /flan trust lets a friend build there.";

    public static readonly Addon[] All =
    [
        new(History, "Who broke it", "Remembers every block broken or placed and everything taken from a chest, so you can see who did it and undo it.",
            On(("paper purpur", new[] { "coreprotect" }), ("fabric", ["ledger"])),
            On(("paper purpur", new[] { "coreprotect" }), ("fabric", ["ledger"])),
            On(("paper purpur", "In the game, ops can type /co inspect and click a block to see its history."),
               ("fabric", "In the game, ops can type /ledger inspect and click a block to see its history."))),
        new(Claims, "Land claims", "Players mark their own land. Nobody else can build there, break things or open the chests.",
            On(("paper purpur", new[] { "griefprevention" }), ("fabric neoforge forge", ["flan"])),
            On(("paper purpur", new[] { "griefprevention" }), ("fabric neoforge forge", ["flan"])),
            On(("paper purpur", Shovel), ("fabric neoforge forge", Hoe))),
        new(Powers, "Powers for ranks", "Lets a rank do single things, like setting the time or kicking someone, without making them an op.",
            On(("paper purpur", new[] { "luckperms" }), ("fabric", ["luckperms", "vanilla-permissions"])),
            On(("paper purpur", new[] { "luckperms" }), ("fabric", ["luckperms", "vanilla-permissions"])),
            On(("paper purpur fabric", "Tick what each rank may do, under Ranks."))),
    ];

    public static Addon Get(string? id) => All.FirstOrDefault(a => a.Id == id) ?? throw new InvalidOperationException("Pick one of the add-ons.");

    public static bool Fits(ServerInstance s, Addon a) => s.IsMinecraft && a.Slugs.ContainsKey(s.Config.Loader);

    static List<Mods.Installed> Jars(ServerInstance s, Addon a, List<Mods.Installed> mods) =>
        a.Ids.TryGetValue(s.Config.Loader, out var ids) ? mods.Where(m => ids.Any(id => Extras.Is(m, id))).ToList() : [];

    /// <summary>Every part is there and switched on.</summary>
    public static bool Has(ServerInstance s, string id) => Fits(s, Get(id)) && Has(s, Get(id), Mods.List(s));

    static bool Has(ServerInstance s, Addon a, List<Mods.Installed> mods) =>
        a.Ids.TryGetValue(s.Config.Loader, out var ids) && ids.All(id => mods.Any(m => m.Enabled && Extras.Is(m, id)));

    public static async Task AddAsync(ServerInstance s, string id, IProgress<string> log, CancellationToken ct = default)
    {
        var a = Get(id);
        if (!Fits(s, a))
            throw new InvalidOperationException($"{a.Name} works on {string.Join(", ", a.Slugs.Keys.Select(l => ServerTypes.Get(l).Name))} servers.");
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        var had = Mods.List(s);
        foreach (var off in Jars(s, a, had).Where(m => !m.Enabled)) Mods.SetEnabled(s, off.File, true);
        var (slugs, ids) = (a.Slugs[s.Config.Loader], a.Ids[s.Config.Loader]);
        try
        {
            for (var i = 0; i < slugs.Length; i++)
                if (!had.Any(m => Extras.Is(m, ids[i]))) await Mods.InstallAsync(s, slugs[i], log, ct);
        }
        catch
        {
            // Half of it would look installed and do nothing.
            foreach (var m in Jars(s, a, Mods.List(s)).Where(m => had.All(h => h.File != m.File)))
                try { File.Delete(Path.Combine(Mods.ModsDir(s), m.File)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { /* the real reason matters more */ }
            throw;
        }
        log.Report($"{a.Name}: ready. It's on from the next start.");
    }

    /// <summary>Takes it off. What it saved (the history, the claims) stays in the server's folder, in case it comes back.</summary>
    public static void Remove(ServerInstance s, string id, IProgress<string> log)
    {
        var a = Get(id);
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        foreach (var m in Jars(s, a, Mods.List(s))) Mods.Retire(s, m.File);
        log.Report($"{a.Name}: taken off.");
    }

    public sealed record Status(string Id, string Name, string About, bool Fits, bool On, string? Use);

    public static List<Status> StatusOf(ServerInstance s)
    {
        if (!s.IsMinecraft) return [];
        var mods = Mods.List(s);
        return All.Select(a => new Status(a.Id, a.Name, a.About, Fits(s, a), Has(s, a, mods), a.Use.GetValueOrDefault(s.Config.Loader))).ToList();
    }

    /// <summary>Teams, stats and the scoreboard work this way from Minecraft 1.13 on.</summary>
    public static bool NewEnough(ServerInstance s) => s.IsMinecraft && (s.Config.McVersion.Length == 0 || ServerTypes.Compare(s.Config.McVersion, "1.13") >= 0);

    /// <summary>Every five minutes while the server runs, and once when it's ready.</summary>
    public static async Task TendAsync(ServerInstance s)
    {
        if (s.State != ServerState.Running || !NewEnough(s)) return;
        try
        {
            await Ranks.ApplyAsync(s);
            await Leaderboards.ShowAsync(s);
        }
        catch (Exception e) // a plugin's file in a shape HostPilot doesn't know must not stop the look after everything else
        {
            s.AppendLog([$"[HostPilot] Ranks and leaderboards: {e.Message}"]);
        }
    }
}

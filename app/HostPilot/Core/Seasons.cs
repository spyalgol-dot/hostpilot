namespace HostPilot.Core;

/// <summary>
/// Seasons: everyone starts fresh in a new world, and the old one stays, with its chapters. Only one world is ever the
/// server's own; an old one is put away in one piece and can be visited as a server of its own, so nothing changes it.
/// </summary>
public static class Seasons
{
    /// <param name="From">When it began; null for the first one, which was there before HostPilot counted seasons.</param>
    /// <param name="To">When the next one began; null for the one that's on now.</param>
    public sealed record Season(int N, string Name, DateTime? From, DateTime? To);

    sealed class Saved { public List<Season> List { get; set; } = []; }

    /// <summary>What a world folder holds that belongs to the add-ons and settings, so it comes along.</summary>
    static readonly string[] Along = ["datapacks", "serverconfig", "paper-world.yml"];

    static string Root(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "seasons"); // not part of backups: each world had its own
    static string FileOf(ServerInstance s) => Path.Combine(Root(s), "seasons.json");
    internal static string WorldOf(ServerInstance s, int n) => Path.Combine(Root(s), n.ToString(System.Globalization.CultureInfo.InvariantCulture), "world");

    /// <summary>All seasons, the first one first. A server that never had a second one is in its first.</summary>
    public static List<Season> Read(ServerInstance s)
    {
        var list = Json.ReadOrSetAside<Saved>(FileOf(s))?.List;
        return list is { Count: > 0 } && list.All(x => x is { Name: not null }) ? list : [new(1, "", null, null)];
    }

    /// <summary>For the World page: each season with what its chapters say about it, the newest first.</summary>
    public static object View(ServerInstance s)
    {
        var book = Storyteller.Book(s);
        return Read(s).AsEnumerable().Reverse().Select(x =>
        {
            var mine = book.Where(c => In(x, c)).ToList();
            var played = mine.SelectMany(c => c.Players).GroupBy(p => p.Name).Select(g => (g.Key, Minutes: g.Sum(p => p.Minutes))).OrderByDescending(p => p.Minutes).ToList();
            return new
            {
                x.N, x.Name, From = x.From ?? Began(mine.FirstOrDefault()), x.To, Now = x.To == null, Chapters = mine.Count, Day = mine.FirstOrDefault()?.Day,
                Players = played.Count, Most = played.Count > 1 ? played[0].Key : null, World = x.To != null && File.Exists(Path.Combine(WorldOf(s, x.N), "level.dat")),
            };
        }).ToList();
    }

    static DateTime? Began(Story.Chapter? c) => c?.Players.SelectMany(p => p.On).Select(on => (DateTime?)on[0]).Min();
    static bool In(Season x, Story.Chapter c) => Began(c) is { } at && (x.From == null || at >= x.From) && (x.To == null || at < x.To);

    /// <summary>Backs up, puts the world away and leaves room for a new one, which the game makes at the next start.</summary>
    public static async Task<string> StartAsync(ServerInstance s, string? name, string? seed, IProgress<string> log, CancellationToken ct = default)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("Only Minecraft servers have seasons.");
        name = Clean(name, 40, "Keep the name under 40 characters.");
        seed = Clean(seed, 64, "That seed is too long.");
        if (s.Turn is { Mine: false } turn) throw new InvalidOperationException(turn.NotNow);
        if (s.Shared != null) throw new InvalidOperationException("Friends host this world too, so a new one would get in their way. Stop sharing it first.");
        using var _ = s.Exclusive("starting a new season");
        if (!File.Exists(Path.Combine(s.WorldDir, "level.dat"))) throw new InvalidOperationException("There's no world yet. Start the server once: that's season 1.");
        var list = Read(s);
        var was = list[^1];
        log.Report($"Backing up season {was.N} first…");
        await Backups.CreateAsync(s, "before-season", log, ct);
        log.Report("Putting the world away…");
        await Task.Run(() => PutAway(s, list, was, name, seed), CancellationToken.None); // from here on it's finished, or undone
        var now = list[^1].N;
        log.Report($"Season {now} is ready. Start the server and it makes the new world.");
        return s.Id;
    }

    static void PutAway(ServerInstance s, List<Season> list, Season was, string name, string seed)
    {
        var (world, kept) = (s.WorldDir, WorldOf(s, was.N));
        if (Directory.Exists(kept)) throw new InvalidOperationException($"Season {was.N} already has a world put away.");
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        var beside = s.DimensionsBesideWorld();
        var undo = new Stack<Action>();
        try
        {
            Files.Move(world, kept);
            undo.Push(() => { if (Directory.Exists(world)) Directory.Delete(world, true); Files.Move(kept, world); });
            foreach (var (from, inside) in beside) // the Nether and End go where every kind of server finds them
            {
                var to = Path.Combine(kept, inside);
                if (Directory.Exists(to)) continue;
                Files.Move(from, to);
                undo.Push(() => Files.Move(to, from));
            }
            foreach (var part in Along)
            {
                var (from, to) = (Path.Combine(kept, part), Path.Combine(world, part));
                if (Directory.Exists(from)) WorldImport.Copy(from, to);
                else if (File.Exists(from)) { Directory.CreateDirectory(world); File.Copy(from, to); }
            }
            var props = PropertiesFile.Load(Path.Combine(s.Dir, "server.properties"));
            var before = props.Get("level-seed") ?? "";
            props.Set("level-seed", seed);
            props.Save(Path.Combine(s.Dir, "server.properties"));
            undo.Push(() => { props.Set("level-seed", before); props.Save(Path.Combine(s.Dir, "server.properties")); });
            var at = DateTime.UtcNow;
            list[^1] = was with { To = at };
            list.Add(new(was.N + 1, name, at, null));
            Json.Write(FileOf(s), new Saved { List = list });
        }
        catch
        {
            while (undo.TryPop(out var back)) back();
            throw;
        }
        Leaderboards.StartOver(s);
    }

    /// <summary>An old season's world as a server of its own, with this one's add-ons and settings. The kept world stays as it is.</summary>
    public static async Task<string> VisitAsync(ServerManager mgr, ServerInstance s, int n, IProgress<string> log, CancellationToken ct = default)
    {
        var world = WorldOf(s, n);
        if (Read(s).Find(x => x.N == n) is not { To: not null } || !File.Exists(Path.Combine(world, "level.dat"))) throw new InvalidOperationException("That season's world isn't here any more.");
        var name = $"{(s.Config.Name.Length > 40 ? s.Config.Name[..40].Trim() : s.Config.Name)}, season {n}";
        if (mgr.All.FirstOrDefault(x => x.Config.Name == name) is { } there) return there.Id; // visited before
        return await ServerCopy.RunAsync(mgr, s, name, log, ct, world);
    }

    static string Clean(string? text, int most, string tooLong)
    {
        text = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length <= most ? text : throw new InvalidOperationException(tooLong);
    }
}

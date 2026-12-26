using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>A rank on a Minecraft server: a word in colour before the name, and what its people may do.</summary>
public sealed class Rank
{
    /// <summary>Six letters HostPilot made up; the game calls the team "hp_" and this.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "gold";
    /// <summary>Ids from <see cref="Ranks.Powers"/>. They work once "Powers for ranks" is on.</summary>
    public List<string> Powers { get; set; } = [];
    public List<string> Players { get; set; } = [];
    /// <summary>Everyone without a rank gets this one after so many hours on the server. 0 = only by hand.</summary>
    public int AfterHours { get; set; }
}

/// <summary>What the running game was last told, so that what's taken away here is taken away there too, also after days off.</summary>
public sealed class RanksDone
{
    public List<string> Teams { get; set; } = [];
    /// <summary>Player → rank in LuckPerms.</summary>
    public Dictionary<string, string> Members { get; set; } = [];
    public List<string> Groups { get; set; } = [];
}

/// <summary>
/// Ranks. How they look is Minecraft's own teams, which work on every kind of server. What they may do goes through
/// LuckPerms, one command at a time: nobody is made an op.
/// </summary>
public static partial class Ranks
{
    public static readonly string[] Colors = ["gold", "yellow", "green", "dark_green", "aqua", "dark_aqua", "blue", "light_purple", "dark_purple", "red", "dark_red", "white", "gray"];

    public sealed record Power(string Id, string Name, string[] Nodes);

    public static readonly Power[] Powers =
    [
        new("time", "Change the time", ["minecraft.command.time"]),
        new("weather", "Change the weather", ["minecraft.command.weather"]),
        new("teleport", "Teleport", ["minecraft.command.teleport", "minecraft.command.tp"]),
        new("gamemode", "Change game mode", ["minecraft.command.gamemode"]),
        new("give", "Give items", ["minecraft.command.give"]),
        new("kick", "Kick players", ["minecraft.command.kick"]),
        new("ban", "Ban players and lift bans", ["minecraft.command.ban", "minecraft.command.pardon", "minecraft.command.banlist"]),
        new("whitelist", "Change the whitelist", ["minecraft.command.whitelist"]),
    ];

    /// <summary>What the host typed, checked and tidied. Throws with what to change.</summary>
    public static List<Rank> Check(List<Rank>? ranks)
    {
        var list = new List<Rank>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ranks ?? [])
        {
            var name = (r.Name ?? "").Trim();
            if (name.Length is 0 or > 16 || name.Any(char.IsControl)) throw new InvalidOperationException("Give each rank a name of up to 16 characters.");
            if (list.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"Two ranks are called {name}.");
            if (!Colors.Contains(r.Color)) throw new InvalidOperationException("Pick one of the colours.");
            if (r.AfterHours is < 0 or > 10_000) throw new InvalidOperationException("Hours have to be between 0 and 10,000.");
            var players = (r.Players ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (players.FirstOrDefault(p => !Player().IsMatch(p)) is { } bad) throw new InvalidOperationException($"\"{bad}\" isn't a player name.");
            if (players.FirstOrDefault(p => !seen.Add(p)) is { } twice) throw new InvalidOperationException($"{twice} is in the list twice. Everyone has one rank.");
            var id = r.Id != null && Made().IsMatch(r.Id) && list.All(x => x.Id != r.Id) ? r.Id : Guid.NewGuid().ToString("n")[..6];
            list.Add(new Rank { Id = id, Name = name, Color = r.Color, AfterHours = r.AfterHours, Players = players, Powers = Powers.Select(p => p.Id).Where((r.Powers ?? []).Contains).ToList() });
        }
        return list.Count > 20 ? throw new InvalidOperationException("Up to 20 ranks.") : list;
    }

    [GeneratedRegex("^[0-9a-f]{6}$")] private static partial Regex Made();
    /// <summary>A Java name, or a phone player's with Floodgate's dot in front.</summary>
    [GeneratedRegex(@"^\.?[A-Za-z0-9_]{1,16}$")] private static partial Regex Player();

    /// <summary>Everyone's rank: the one the host gave them, or else the longest-serving one they've earned.</summary>
    internal static Dictionary<string, Rank> Who(List<Rank> ranks, IEnumerable<(string name, double hours)> played)
    {
        var who = new Dictionary<string, Rank>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ranks) foreach (var p in r.Players) who[p] = r;
        var earned = ranks.Where(r => r.AfterHours > 0).OrderByDescending(r => r.AfterHours).ToList();
        foreach (var (name, hours) in earned.Count == 0 ? [] : played)
            if (Player().IsMatch(name) && !who.ContainsKey(name) && earned.FirstOrDefault(r => hours >= r.AfterHours) is { } r) who[name] = r;
        return who;
    }

    /// <summary>What to type in the console to make the game match, and what will have been done then.</summary>
    /// <param name="powers">LuckPerms is on this server.</param>
    /// <param name="uuid">A player's id, which LuckPerms wants for people who are offline.</param>
    internal static (List<string> commands, RanksDone done) Commands(List<Rank> ranks, Dictionary<string, Rank> who, RanksDone before, bool powers, Func<string, string?> uuid)
    {
        List<string> c = [];
        var done = new RanksDone { Teams = ranks.Select(r => r.Id).ToList() };
        foreach (var gone in before.Teams.Except(done.Teams)) c.Add($"team remove hp_{gone}");
        foreach (var r in ranks)
        {
            c.Add($"team add hp_{r.Id}"); // also when it was there: a new world has no teams. The game only says no.
            c.Add($"team modify hp_{r.Id} color {r.Color}");
            c.Add($"team modify hp_{r.Id} prefix {System.Text.Json.JsonSerializer.Serialize(new { text = $"[{r.Name}] ", color = r.Color })}");
            c.Add($"team empty hp_{r.Id}");
            foreach (var (name, _) in who.Where(w => w.Value.Id == r.Id)) c.Add($"team join hp_{r.Id} {name}");
        }
        if (!powers) // LuckPerms is off: what it was told stays noted, for when it's back
        {
            (done.Members, done.Groups) = (before.Members, before.Groups);
            return (c, done);
        }
        string User(string name) => uuid(name) ?? name;
        var can = ranks.Where(r => r.Powers.Count > 0).ToList();
        foreach (var (name, rank) in before.Members)
            if (!who.TryGetValue(name, out var now) || now.Id != rank || now.Powers.Count == 0) c.Add($"lp user {User(name)} parent remove hp_{rank}");
        foreach (var gone in before.Groups.Except(can.Select(r => r.Id))) c.Add($"lp deletegroup hp_{gone}");
        foreach (var r in can)
        {
            c.Add($"lp creategroup hp_{r.Id}");
            foreach (var p in Powers)
                foreach (var node in p.Nodes)
                    c.Add($"lp group hp_{r.Id} permission {(r.Powers.Contains(p.Id) ? $"set {node} true" : $"unset {node}")}");
            foreach (var (name, _) in who.Where(w => w.Value.Id == r.Id))
            {
                c.Add($"lp user {User(name)} parent add hp_{r.Id}");
                done.Members[name] = r.Id;
            }
        }
        done.Groups = can.Select(r => r.Id).ToList();
        return (c, done);
    }

    static readonly SemaphoreSlim _one = new(1, 1);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ServerInstance, string> _last = [];

    internal static void Forget(ServerInstance s) => _last.Remove(s);

    /// <summary>Makes the running game match the ranks in the panel. Does nothing when it already does.</summary>
    public static async Task ApplyAsync(ServerInstance s)
    {
        if (s.State != ServerState.Running || !Community.NewEnough(s)) return;
        await _one.WaitAsync();
        try
        {
            var (ranks, before) = (s.Config.Ranks, s.Config.RanksDone);
            if (ranks.Count == 0 && before.Teams.Count == 0 && before.Groups.Count == 0 && before.Members.Count == 0) return;
            var known = PlayerDirectory.List(s);
            var ids = known.GroupBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Uuid, StringComparer.OrdinalIgnoreCase);
            var hours = ranks.Any(r => r.AfterHours > 0) ? Leaderboards.HoursPlayed(s) : [];
            var who = Who(ranks, known.Select(k => (k.Name, hours.GetValueOrDefault(k.Uuid))));
            var (commands, done) = Commands(ranks, who, before, Community.Has(s, Community.Powers), n => ids.GetValueOrDefault(n));
            var all = string.Join('\n', commands);
            if (_last.TryGetValue(s, out var last) && last == all) return;
            foreach (var c in commands) await s.SendAsync(c);
            s.UpdateConfig(c => c.RanksDone = done);
            // The second round is shorter (nothing to add or take away any more), and that's the one that repeats.
            _last.AddOrUpdate(s, string.Join('\n', Commands(ranks, who, done, Community.Has(s, Community.Powers), n => ids.GetValueOrDefault(n)).commands));
        }
        finally { _one.Release(); }
    }

    /// <summary>Paper leaves ranks out of the chat unless this line of its settings says otherwise. Before every start.</summary>
    public static void Prepare(ServerInstance s)
    {
        if (!s.IsMinecraft || s.Config.Ranks.Count == 0) return;
        var file = Path.Combine(s.Dir, "config", "paper-world-defaults.yml");
        const string key = "use-vanilla-world-scoreboard-name-coloring";
        if (File.Exists(file) && File.ReadAllText(file).Contains(key + ":")) Extras.SetLine(file, key, "true");
    }
}

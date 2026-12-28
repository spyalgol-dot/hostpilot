using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Games and extras for a night together: each is a ready-made script (<see cref="FunScripts"/>), switched on and started
/// from the panel or by asking the assistant. A script the owner already changed is used the way it is.
/// </summary>
public static class Fun
{
    /// <param name="Start">The !command that begins a round; null for something that is simply on or off.</param>
    /// <param name="Least">How many players it takes.</param>
    public sealed record Game(string Id, string? Start = null, string? Stop = null, int Least = 1);

    public static readonly Game[] All =
    [
        new("mayhem", "mayhem", "stopmayhem"),
        new("secret-roles", "secretroles", "stoproles", 3),
        new("death-swap", "deathswap", "stopswap", 2),
        new("item-race", "itemrace", "stoprace"),
        new("manhunt", "manhunt", "stophunt", 2),
        new("vote-night", "votenight"),
        new("bounties"),
        new("world-quests"),
        new("trophies"),
    ];

    public static Game Get(string? id) => All.FirstOrDefault(g => g.Id == id) ?? throw new InvalidOperationException("Pick one of the games.");
    /// <summary>A game with a start, by its id or its name in any spelling. Null for anything else.</summary>
    public static Game? Find(string? words)
    {
        static string Squash(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z]", "");
        var want = Squash(words ?? "");
        return want.Length == 0 ? null : All.FirstOrDefault(g => g.Start != null && (Squash(g.Id) == want || Squash(Script(g).Title) == want));
    }

    internal static ScriptTemplates.Template Script(Game g) => ScriptTemplates.All.First(t => t.Id == g.Id);

    static string File(Game g) => g.Id + ".js";
    static bool There(ServerInstance s, Game g) => System.IO.File.Exists(Path.Combine(s.Scripts.Dir, File(g)));
    static bool On(ServerInstance s, Game g) => There(s, g) && !s.Config.DisabledScripts.Contains(File(g), StringComparer.OrdinalIgnoreCase);

    static void Minecraft(ServerInstance s)
    {
        if (!Community.NewEnough(s)) throw new InvalidOperationException("These games need a Minecraft server with version 1.13 or newer.");
    }

    public static void Switch(ServerInstance s, string id, bool on)
    {
        Minecraft(s);
        var g = Get(id);
        if (on == On(s, g)) return;
        if (on && !There(s, g))
        {
            Directory.CreateDirectory(s.Scripts.Dir);
            Files.WriteAtomic(Path.Combine(s.Scripts.Dir, File(g)), Script(g).Code);
        }
        s.UpdateConfig(c =>
        {
            var others = c.DisabledScripts.Where(f => !string.Equals(f, File(g), StringComparison.OrdinalIgnoreCase));
            c.DisabledScripts = on ? [.. others] : [.. others, File(g)]; // a new list: a script may be reading the old one
        });
        s.Scripts.Reload(File(g));
    }

    /// <summary>Why it can't start now, or null.</summary>
    internal static string? Not(ServerInstance s, Game g, bool up, int players) =>
        g.Start == null ? "That one is on or off, it has no start." :
        !up ? $"Start {s.Config.Name} first." :
        players < g.Least ? g.Least == 1 ? "Nobody is online to play." : $"{Script(g).Title} needs at least {g.Least} players online." : null;

    public static async Task StartAsync(ServerInstance s, string id)
    {
        Minecraft(s);
        var g = Get(id);
        if (Not(s, g, s.Scripts.Up, s.Scripts.Online.Count) is { } why) throw new InvalidOperationException(why);
        Switch(s, id, true);
        // A vote needs something to vote for.
        if (g.Id == "vote-night" && !All.Any(x => x is { Start: not null } && x != g && On(s, x)))
            foreach (var x in new[] { "mayhem", "item-race" }) Switch(s, x, true);
        var who = g.Id == "manhunt" ? s.Scripts.Online[Random.Shared.Next(s.Scripts.Online.Count)] : "";
        var said = await s.Scripts.AsHostAsync(g.Start!, who)
            ?? throw new InvalidOperationException($"The script {File(g)} on this server no longer has !{g.Start}. Look at it on the Scripts page.");
        if (said.bad) throw new InvalidOperationException(said.text);
    }

    public static async Task StopAsync(ServerInstance s, string id)
    {
        if (Get(id).Stop is { } stop && await s.Scripts.AsHostAsync(stop) is { bad: true } said) throw new InvalidOperationException(said.text);
    }

    public sealed record Trophy(string Name, string[] Won);
    public sealed record Entry(string Id, string Title, string About, bool On, bool Starts, bool Stops, int Least);

    public static List<Entry> List(ServerInstance s) => !Community.NewEnough(s) ? [] :
        [.. All.Select(g => (g, t: Script(g))).Select(x => new Entry(x.g.Id, x.t.Title, x.t.Description, On(s, x.g), x.g.Start != null, x.g.Stop != null, x.g.Least))];

    /// <summary>Who won which trophies, most first: from what the script remembers, so only names and ids of the right shape count.</summary>
    public static List<Trophy> Trophies(ServerInstance s) => s.Scripts.Stored(all => all["trophies"] is not JsonObject players ? [] : players
        .Where(p => PlayerLines.IsName(p.Key) || p.Key.StartsWith('.') && PlayerLines.IsName(p.Key[1..]))
        .Select(p => new Trophy(p.Key, [.. ((p.Value as JsonObject)?["won"] as JsonObject ?? []).Select(w => w.Key).Where(k => Regex.IsMatch(k, "^[a-z]{1,20}$")).Take(50)]))
        .Where(t => t.Won.Length > 0).OrderByDescending(t => t.Won.Length).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Take(100).ToList());
}

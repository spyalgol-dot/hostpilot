using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Who played most, dug most, died most: read from the statistics Minecraft itself saves in the world, so it needs no
/// add-on and already counts everything from before. "This week" is counted from Monday.
/// </summary>
public static class Leaderboards
{
    /// <param name="Per">How much of what Minecraft counts makes one unit shown: 72,000 ticks are an hour.</param>
    public sealed record Board(string Id, string Name, string Unit, long Per, string[] Stats);

    public static readonly Board[] All =
    [
        new("time", "Time played", "hours", 72_000, ["play_time", "play_one_minute"]), // counted in ticks under both names
        new("mined", "Blocks mined", "blocks", 1, []),
        new("mobs", "Mobs killed", "mobs", 1, ["mob_kills"]),
        new("travelled", "Distance travelled", "km", 100_000, ["walk_one_cm", "sprint_one_cm", "swim_one_cm", "aviate_one_cm", "boat_one_cm", "horse_one_cm", "minecart_one_cm", "crouch_one_cm", "strider_one_cm", "pig_one_cm", "climb_one_cm", "walk_on_water_one_cm", "walk_under_water_one_cm"]),
        new("deaths", "Deaths", "deaths", 1, ["deaths"]),
        new("players", "Players killed", "players", 1, ["player_kills"]),
        new("fish", "Fish caught", "fish", 1, ["fish_caught"]),
        new("animals", "Animals bred", "animals", 1, ["animals_bred"]),
        new("trades", "Villager trades", "trades", 1, ["traded_with_villager"]),
    ];

    public static Board Get(string? id) => All.FirstOrDefault(b => b.Id == id) ?? throw new InvalidOperationException("Pick one of the leaderboards.");

    public sealed record Place(string Name, string Uuid, long Value, string Text);
    public sealed record Table(string Id, string Name, List<Place> Ever, List<Place> Week, Place? LastWeek);

    // ---------- what the world says ----------

    static readonly Dictionary<string, (DateTime at, Dictionary<string, long> counts)> _read = [];

    /// <summary>One player's counts from their stats file.</summary>
    internal static Dictionary<string, long> Counts(JsonNode? file)
    {
        var counts = new Dictionary<string, long>();
        if (file?["stats"] is not JsonObject stats) return counts;
        long N(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? Math.Max(0, l) : 0;
        foreach (var b in All)
            counts[b.Id] = b.Id == "mined"
                ? (stats["minecraft:mined"] as JsonObject)?.Sum(kv => N(kv.Value)) ?? 0
                : b.Stats.Sum(k => N(stats["minecraft:custom"]?["minecraft:" + k]));
        return counts;
    }

    static Dictionary<string, Dictionary<string, long>> Totals(ServerInstance s)
    {
        var all = new Dictionary<string, Dictionary<string, long>>();
        foreach (var dir in new[] { Path.Combine(s.WorldDir, "players", "stats"), Path.Combine(s.WorldDir, "stats") }.Where(Directory.Exists))
            foreach (var f in new DirectoryInfo(dir).GetFiles("*.json"))
            {
                var uuid = Path.GetFileNameWithoutExtension(f.Name).ToLowerInvariant();
                if (!Guid.TryParse(uuid, out _) || all.ContainsKey(uuid)) continue;
                lock (_read)
                    if (_read.TryGetValue(f.FullName, out var kept) && kept.at == f.LastWriteTimeUtc) { all[uuid] = kept.counts; continue; }
                try
                {
                    var counts = Counts(Json.ReadNode(f.FullName));
                    lock (_read) _read[f.FullName] = (f.LastWriteTimeUtc, counts);
                    all[uuid] = counts;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { } // being saved right now: next time
            }
        return all;
    }

    // ---------- weeks ----------

    /// <summary>Where every count stood on Monday, and who won the week before.</summary>
    internal sealed class Week
    {
        public string Monday { get; set; } = "";
        public Dictionary<string, Dictionary<string, long>> Start { get; set; } = [];
        public Dictionary<string, Place> Won { get; set; } = [];
    }

    static string WeekFile(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "leaderboards.json");

    /// <summary>A new season: everyone starts at nothing, and last week's winners belonged to the old world.</summary>
    internal static void StartOver(ServerInstance s) { lock (_gate) File.Delete(WeekFile(s)); }

    internal static string MondayOf(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static long Since(Week w, string uuid, string board, long now) =>
        // Someone who wasn't there on Monday started at nothing. Fewer than on Monday: the world was reset, so all of it is new.
        w.Start.TryGetValue(uuid, out var start) && start.GetValueOrDefault(board) is var then && now >= then ? now - then : now;

    static List<Place> Rank(Dictionary<string, Dictionary<string, long>> counts, Dictionary<string, string> names, Board b, int most) =>
        counts.Where(p => names.ContainsKey(p.Key) && p.Value.GetValueOrDefault(b.Id) > 0)
            .Select(p => new Place(names[p.Key], p.Key, p.Value[b.Id], Text(b, p.Value[b.Id])))
            .OrderByDescending(p => p.Value).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(most).ToList();

    internal static string Text(Board b, long value) => b.Per == 1
        ? value.ToString("N0", CultureInfo.InvariantCulture)
        : ((double)value / b.Per).ToString(value >= b.Per * 100 ? "N0" : "0.#", CultureInfo.InvariantCulture) + (b.Unit == "hours" ? " h" : " " + b.Unit);

    static readonly object _gate = new();

    public static List<Table> Read(ServerInstance s, DateTime? now = null, int most = 10)
    {
        if (!Community.NewEnough(s)) return [];
        var totals = Totals(s);
        var names = PlayerDirectory.List(s).Where(p => PlayerLines.IsName(p.Name) || p.Name.StartsWith('.')).GroupBy(p => p.Uuid).ToDictionary(g => g.Key, g => g.First().Name);
        Dictionary<string, Dictionary<string, long>> InWeek(Week w) =>
            totals.ToDictionary(p => p.Key, p => p.Value.ToDictionary(c => c.Key, c => Since(w, p.Key, c.Key, c.Value)));
        Week week;
        lock (_gate)
        {
            week = Json.ReadOrSetAside<Week>(WeekFile(s)) ?? new();
            var monday = MondayOf(now ?? DateTime.Now);
            if (string.CompareOrdinal(week.Monday, monday) < 0)
            {
                var ended = InWeek(week);
                week = new Week
                {
                    Monday = monday,
                    Start = totals,
                    // The very first time there's no Monday to count from, so nobody won.
                    Won = week.Monday.Length == 0 ? [] : All.Select(b => (b.Id, first: Rank(ended, names, b, 1).FirstOrDefault())).Where(x => x.first != null).ToDictionary(x => x.Id, x => x.first!),
                };
                Directory.CreateDirectory(Path.GetDirectoryName(WeekFile(s))!);
                Json.Write(WeekFile(s), week);
            }
        }
        var inWeek = InWeek(week);
        return All.Select(b => new Table(b.Id, b.Name, Rank(totals, names, b, most), Rank(inWeek, names, b, most), week.Won.GetValueOrDefault(b.Id))).ToList();
    }

    /// <summary>How long each player has played, in hours, by UUID.</summary>
    internal static Dictionary<string, double> HoursPlayed(ServerInstance s) => Totals(s).ToDictionary(p => p.Key, p => p.Value.GetValueOrDefault("time") / 72_000.0);

    /// <summary>How many advancements a player has, recipes left out; null when the world doesn't say.</summary>
    internal static int? Advancements(ServerInstance s, string uuid)
    {
        if (!Guid.TryParse(uuid, out var id)) return null;
        foreach (var file in new[] { Path.Combine(s.WorldDir, "players", "advancements", $"{id}.json"), Path.Combine(s.WorldDir, "advancements", $"{id}.json") })
            try
            {
                if (new FileInfo(file) is not { Exists: true, Length: < 4 << 20 }) continue;
                return Json.ReadNode(file) is JsonObject all
                    ? all.Count(a => !a.Key.Contains(":recipes/") && a.Value is JsonObject o && o["done"] is JsonValue v && v.TryGetValue<bool>(out var done) && done) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        return null;
    }

    // ---------- in the game ----------

    const string Objective = "hp_board";

    sealed class Shown { public string? What; public HashSet<string> Names = []; }
    static readonly ConditionalWeakTable<ServerInstance, Shown> _shown = [];

    /// <summary>A start forgets what the last run had on the screen.</summary>
    internal static void Forget(ServerInstance s) => _shown.Remove(s);

    /// <summary>The commands that put this board at the side of everyone's screen, or take it away.</summary>
    internal static List<string> Commands(Board? b, bool week, List<Place> places, string? before, HashSet<string> namesBefore)
    {
        if (b == null) return before == null ? [] : [$"scoreboard objectives remove {Objective}"];
        var title = System.Text.Json.JsonSerializer.Serialize(new { text = $"{b.Name}{(week ? " this week" : "")}{(b.Per == 1 ? "" : $" ({b.Unit})")}", color = "gold" });
        List<string> commands = [];
        if (before != What(b, week)) commands.AddRange([$"scoreboard objectives remove {Objective}", $"scoreboard objectives add {Objective} dummy {title}", $"scoreboard objectives setdisplay sidebar {Objective}"]);
        else commands.AddRange(namesBefore.Except(places.Select(p => p.Name)).Select(n => $"scoreboard players reset {n} {Objective}"));
        commands.AddRange(places.Select(p => $"scoreboard players set {p.Name} {Objective} {Math.Min(int.MaxValue, p.Value / b.Per)}"));
        return commands;
    }

    static string What(Board b, bool week) => $"{b.Id}{(week ? " week" : "")}";

    /// <summary>Keeps the board on everyone's screen up to date, when the host wants one.</summary>
    public static async Task ShowAsync(ServerInstance s)
    {
        var b = All.FirstOrDefault(x => x.Id == s.Config.Board);
        if (b == null && !s.Config.BoardShown) return;
        var week = s.Config.BoardWeekly;
        var table = b == null ? null : Read(s).First(t => t.Id == b.Id);
        var places = (table == null ? [] : week ? table.Week : table.Ever).Where(p => PlayerLines.IsName(p.Name)).ToList();
        var shown = _shown.GetOrCreateValue(s);
        foreach (var c in Commands(b, week, places, b == null ? "on" : shown.What, shown.Names)) await s.SendAsync(c);
        (shown.What, shown.Names) = (b == null ? null : What(b, week), places.Select(p => p.Name).ToHashSet());
        if (s.Config.BoardShown != (b != null)) s.UpdateConfig(c => c.BoardShown = b != null);
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// "Who broke it": what everyone broke, placed and took, read from the file that CoreProtect (Paper) or Ledger (Fabric)
/// keeps, and undoing one person's work through that add-on's own command.
/// </summary>
public static partial class BlockHistory
{
    /// <param name="Who">A player, or what did it: "Creeper", "TNT", "Fire".</param>
    /// <param name="Did">broke, placed, took, put in or killed.</param>
    /// <param name="Count">How many in one go: neighbouring changes of the same kind are one line.</param>
    public sealed record Change(string Who, bool Player, string Did, string What, int Count, DateTime At, string World, int X, int Y, int Z, bool Undone);

    /// <summary>One person's total, for picking whose work to undo.</summary>
    public sealed record Person(string Who, bool Player, int Broke, int Placed, int Took, int PutIn, int Killed, DateTime Last, bool Undone);

    public sealed record Page(List<Person> People, List<Change> Changes, bool More);

    /// <summary>One change as the add-on wrote it. Source is what its command calls whoever did it.</summary>
    internal sealed record Raw(string Source, bool Player, string Did, string What, int Count, DateTime At, string World, int X, int Y, int Z, bool Undone);

    public static readonly int[] Hours = [1, 3, 12, 24, 72, 168];
    const int MostRows = 60_000;

    /// <summary>The add-on's file, or null when it isn't there (yet): it's made at the first start with the add-on.</summary>
    internal static (string file, bool ledger)? Find(ServerInstance s)
    {
        if (!s.IsMinecraft) return null;
        var core = Path.Combine(s.Dir, "plugins", "CoreProtect", "database.db");
        if (ServerTypes.AddonDir(s.Config) == "plugins") return File.Exists(core) ? (core, false) : null;
        foreach (var dir in new[] { s.WorldDir, s.Dir }.Where(Directory.Exists))
            if (Directory.EnumerateFiles(dir, "*ledger*").FirstOrDefault(f => Path.GetExtension(f).ToLowerInvariant() is ".sqlite" or ".db") is { } f) return (f, true);
        return null;
    }

    // ---------- reading ----------

    /// <summary>What happened in the last hours, newest first.</summary>
    /// <param name="who">Only this person, or null for everyone.</param>
    public static Page Read(ServerInstance s, int hours, string? who = null, int most = 200, DateTime? now = null)
    {
        if (Find(s) is not var (file, ledger)) return new([], [], false);
        var since = (now ?? DateTime.UtcNow).AddHours(-Math.Clamp(hours, 1, 24 * 31));
        using var db = new Sqlite(file);
        var rows = (ledger ? Ledger(db, since) : CoreProtect(db, since)).Take(MostRows).ToList();
        var people = rows.GroupBy(r => (r.Source, r.Player)).Select(g => new Person(Named(g.Key.Source, g.Key.Player), g.Key.Player,
            Sum(g, "broke"), Sum(g, "placed"), Sum(g, "took"), Sum(g, "put in"), Sum(g, "killed"), g.Max(r => r.At), g.All(r => r.Undone)))
            .OrderByDescending(p => p.Player).ThenByDescending(p => p.Broke + p.Took).ToList();
        var lines = Group(who == null ? rows : rows.Where(r => Named(r.Source, r.Player).Equals(who, StringComparison.OrdinalIgnoreCase)));
        return new(people, lines.Take(most).ToList(), lines.Count > most || rows.Count == MostRows);
    }

    static int Sum(IEnumerable<Raw> rows, string did) => rows.Where(r => r.Did == did).Sum(r => r.Count);

    /// <summary>Digging out a room is one line, not three hundred: the same person doing the same to the same kind of thing, close by and within a minute.</summary>
    internal static List<Change> Group(IEnumerable<Raw> newestFirst)
    {
        var lines = new List<Change>();
        var open = new Dictionary<(string, string, string, string, bool), (int line, Raw last)>();
        foreach (var r in newestFirst)
        {
            var key = (r.Source, r.Did, r.What, r.World, r.Undone);
            if (open.TryGetValue(key, out var o) && o.last.At - r.At <= TimeSpan.FromMinutes(1)
                && Math.Abs(o.last.X - r.X) <= 24 && Math.Abs(o.last.Y - r.Y) <= 24 && Math.Abs(o.last.Z - r.Z) <= 24)
            {
                lines[o.line] = lines[o.line] with { Count = lines[o.line].Count + r.Count };
                open[key] = (o.line, r);
                continue;
            }
            open[key] = (lines.Count, r);
            lines.Add(new(Named(r.Source, r.Player), r.Player, r.Did, Pretty(r.What), r.Count, r.At, World(r.World), r.X, r.Y, r.Z, r.Undone));
        }
        return lines;
    }

    static IEnumerable<Raw> CoreProtect(Sqlite db, DateTime since)
    {
        var from = new DateTimeOffset(since).ToUnixTimeSeconds();
        // Blocks and chests are two tables; both are read newest first and zipped together by time.
        var blocks = db.Rows("""
            SELECT b.time, u.user, w.world, b.x, b.y, b.z, CASE WHEN b.action = 3 THEN e.entity ELSE m.material END, b.action, b.rolled_back, 1
            FROM co_block b LEFT JOIN co_user u ON u.id = b.user LEFT JOIN co_world w ON w.id = b.wid
            LEFT JOIN co_material_map m ON m.id = b.type LEFT JOIN co_entity_map e ON e.id = b.type
            WHERE b.time >= ?1 AND b.action IN (0, 1, 3) ORDER BY b.rowid DESC LIMIT ?2
            """, from, MostRows);
        var chests = db.Rows("""
            SELECT c.time, u.user, w.world, c.x, c.y, c.z, m.material, c.action, c.rolled_back, c.amount
            FROM co_container c LEFT JOIN co_user u ON u.id = c.user LEFT JOIN co_world w ON w.id = c.wid
            LEFT JOIN co_material_map m ON m.id = c.type
            WHERE c.time >= ?1 AND c.action IN (0, 1) ORDER BY c.rowid DESC LIMIT ?2
            """, from, MostRows);
        Raw? Make(object?[] r, bool chest) => r[1] is not string user || user.Length == 0 ? null : new(user, user[0] != '#',
            (Int(r[7]), chest) switch { (0, false) => "broke", (1, false) => "placed", (3, _) => "killed", (0, true) => "took", _ => "put in" },
            r[6] as string ?? "something", Math.Max(1, Int(r[9])), DateTimeOffset.FromUnixTimeSeconds((long)r[0]!).UtcDateTime,
            r[2] as string ?? "world", Int(r[3]), Int(r[4]), Int(r[5]), (Int(r[8]) & 1) == 1);
        return blocks.Select(r => Make(r, false)).Concat(chests.Select(r => Make(r, true))).OfType<Raw>().OrderByDescending(r => r.At);
    }

    static IEnumerable<Raw> Ledger(Sqlite db, DateTime since)
    {
        foreach (var r in db.Rows("""
            SELECT a.time, p.player_name, s.name, w.identifier, a.x, a.y, a.z, i.action_identifier, o.identifier, q.identifier, a.rolled_back
            FROM actions a JOIN ActionIdentifiers i ON i.id = a.action_id
            LEFT JOIN players p ON p.id = a.player_id LEFT JOIN sources s ON s.id = a.source
            LEFT JOIN worlds w ON w.id = a.world_id
            LEFT JOIN ObjectIdentifiers o ON o.id = a.object_id LEFT JOIN ObjectIdentifiers q ON q.id = a.old_object_id
            ORDER BY a.id DESC
            """))
        {
            if (Time(r[0]) is not { } at) continue;
            if (at < since) yield break; // newest first: everything after this is older
            var did = (r[7] as string) switch
            {
                "block-break" => "broke", "block-place" => "placed", "item-remove" => "took", "item-insert" => "put in", "entity-kill" => "killed", _ => null,
            };
            if (did == null) continue;
            var player = r[1] as string;
            if ((player ?? r[2] as string) is not { Length: > 0 } source) continue;
            var (thing, old) = (r[8] as string ?? "something", r[9] as string);
            yield return new(source, player != null, did, did == "broke" && old != null && !old.EndsWith(":air") ? old : thing, 1, at,
                r[3] as string ?? "minecraft:overworld", Int(r[4]), Int(r[5]), Int(r[6]), Int(r[10]) != 0);
        }
    }

    static int Int(object? v) => v switch { long l => (int)Math.Clamp(l, int.MinValue, int.MaxValue), double d => (int)d, _ => 0 };

    /// <summary>Ledger's times: text in UTC, or a number of (milli)seconds.</summary>
    internal static DateTime? Time(object? v) => v switch
    {
        string t when DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) => at,
        long n => DateTimeOffset.FromUnixTimeMilliseconds(n > 100_000_000_000 ? n : n * 1000).UtcDateTime,
        _ => null,
    };

    /// <summary>"minecraft:oak_log" → "oak log".</summary>
    internal static string Pretty(string id) => id[(id.LastIndexOf(':') + 1)..].Replace('_', ' ').ToLowerInvariant();

    static string World(string w)
    {
        var name = w[(w.LastIndexOf(':') + 1)..];
        return name.EndsWith("the_nether") || name.EndsWith("_nether") ? "the Nether" : name.EndsWith("the_end") ? "the End" : "";
    }

    static string Named(string source, bool player)
    {
        if (player) return source;
        var words = Pretty(source.TrimStart('#'));
        return words == "tnt" ? "TNT" : words.Length == 0 ? "Something" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    // ---------- undoing ----------

    [GeneratedRegex(@"^[#@]?[A-Za-z0-9_.\-]{1,32}$")]
    private static partial Regex SafeSource();

    /// <summary>The add-on's command that undoes (or brings back) what somebody did in the last hours, everywhere.</summary>
    internal static string Command(bool ledger, string source, bool player, int hours, bool restore)
    {
        if (!Hours.Contains(hours)) throw new InvalidOperationException("Pick how far back to go.");
        if (!SafeSource().IsMatch(source)) throw new InvalidOperationException("That name can't be undone from here.");
        var verb = restore ? "restore" : "rollback";
        return ledger
            ? $"ledger {verb} source:{(player ? "" : "@")}{source.TrimStart('@')} after:{hours}h range:@global"
            : $"co {verb} u:{source} t:{hours}h r:#global";
    }

    /// <summary>Undoes what one person did, or brings it back, and says how much changed. The server has to run: the add-on does it.</summary>
    public static async Task<string> UndoAsync(ServerInstance s, string who, int hours, bool restore, bool backup, IProgress<string> log, CancellationToken ct = default)
    {
        if (Find(s) is not var (file, ledger)) throw new InvalidOperationException("There's no history yet. It's kept from the first start with the add-on.");
        if (s.State != ServerState.Running) throw new InvalidOperationException("Start the server first. The add-on does this while the server runs.");
        var since = DateTime.UtcNow.AddHours(-hours);
        List<Raw> Mine()
        {
            using var db = new Sqlite(file);
            return (ledger ? Ledger(db, since) : CoreProtect(db, since)).Take(MostRows)
                .Where(r => Named(r.Source, r.Player).Equals(who, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        var before = Mine();
        var todo = before.Count(r => r.Undone == restore);
        if (todo == 0) throw new InvalidOperationException(restore ? $"There's nothing of {who}'s to bring back." : $"{who} changed nothing in that time, or it's already undone.");
        var command = Command(ledger, before[0].Source, before[0].Player, hours, restore);
        if (backup)
        {
            log.Report("Making a backup first…");
            await Backups.CreateAsync(s, "before-undo", log, ct);
        }
        log.Report(restore ? $"Bringing back what {who} did…" : $"Undoing what {who} did…");
        await s.SendAsync(command);
        // The add-on answers in its own time and only in the game's console, so its file tells when it's through:
        // the marks change, then stop changing.
        var (last, still) = (todo, 0);
        for (var i = 0; i < 90 && still < 3; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(i < 3 ? 1 : 2), ct);
            var left = Mine().Count(r => r.Undone == restore);
            still = left < todo && left == last ? still + 1 : 0;
            last = left;
            if (left == 0) break;
        }
        var done = todo - last;
        if (done <= 0) throw new InvalidOperationException("The add-on didn't confirm it. Look on the Console page for its answer.");
        return restore ? $"Brought back {done:N0} of {who}'s changes." : $"Undid {done:N0} of {who}'s changes.";
    }
}

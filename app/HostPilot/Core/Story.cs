using System.Text.RegularExpressions;
using static HostPilot.Core.StoryNotes;

namespace HostPilot.Core;

/// <summary>
/// Turns a server's notes into a book: one chapter per day played, with what happened in it. Only facts, no sentences:
/// the panel has the ready-made ones, in every language. Names in it are other people's words: plain text only.
/// </summary>
public static partial class Story
{
    /// <summary>Someone's time on the server.</summary>
    /// <param name="On">From when to when, in UTC.</param>
    public sealed record Player(string Name, int Minutes, List<DateTime[]> On, int Deaths, int Goals);

    /// <summary>One thing that happened. Several of a kind close together are one beat.</summary>
    /// <param name="K">arrive, new, back, death, pvp, goal, goals, crash or end.</param>
    /// <param name="What">The advancement, or for a death its cause (see <see cref="Cause"/>).</param>
    /// <param name="By">The mob or player who did it.</param>
    /// <param name="First">The first time on this server.</param>
    public sealed record Beat(DateTime T, string K, List<string> Who, string? What = null, string? By = null, int Count = 1, bool First = false);

    /// <param name="Title">goal, start, new, rivals, again, rough, crashes, long, alone or quiet.</param>
    public sealed record Chapter(int N, DateOnly Day, string Title, string? A, string? B, int Minutes, List<Player> Players, List<Beat> Beats);

    /// <summary>A day in the book ends when people sleep, not at midnight.</summary>
    const int DayStartsAt = 5;
    static readonly TimeSpan Together = TimeSpan.FromMinutes(30), SameSpree = TimeSpan.FromHours(1);
    const int MaxBeats = 40;

    /// <summary>How much an advancement matters in a story. The rest is only counted.</summary>
    static readonly Dictionary<string, int> Goals = new(StringComparer.Ordinal)
    {
        ["Free the End"] = 100, ["How Did We Get Here?"] = 90, ["Withering Heights"] = 80, ["Beaconator"] = 75, ["The End?"] = 70,
        ["Sky's the Limit"] = 65, ["Cover Me in Debris"] = 65, ["We Need to Go Deeper"] = 60, ["Hero of the Village"] = 60, ["Diamonds!"] = 57,
        ["Return to Sender"] = 50, ["Postmortal"] = 45, ["Eye Spy"] = 45, ["Enchanter"] = 40, ["A Terrible Fortress"] = 40, ["Cover Me with Diamonds"] = 40,
        ["Into Fire"] = 35, ["Acquire Hardware"] = 25, ["Ice Bucket Challenge"] = 25, ["Isn't It Iron Pick"] = 20, ["Stone Age"] = 15,
    };
    const int RareGoal = 55;
    static int Weight(string goal, bool big) => Goals.TryGetValue(goal, out var w) ? w : big ? RareGoal : 0;

    /// <summary>Everything written down, as chapters, the oldest first. Days nobody played have none.</summary>
    /// <param name="until">When the notes end: now for a server that's on, or players still on would seem to have left at the last note.</param>
    public static List<Chapter> Chapters(IEnumerable<Note> notes, TimeZoneInfo zone, IReadOnlyCollection<string>? leftOut = null, DateTime? until = null)
    {
        bool Out(string? name) => name != null && leftOut?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
        var book = new List<Chapter>();
        var seen = new Dictionary<string, DateTime>(StringComparer.Ordinal); // everyone there ever was, and when they were last there
        var done = new HashSet<string>(StringComparer.Ordinal); // what somebody did before
        var titles = new Queue<string>();
        foreach (var day in Days(notes.Where(n => !Out(n.Who) && !(n.Pvp && Out(n.By))), zone))
            if (Tell(day, zone, seen, done, titles, book.Count + 1, until) is { } chapter) book.Add(chapter);
        return book;
    }

    static DateOnly DayOf(DateTime utc, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone).AddHours(-DayStartsAt));

    /// <summary>A night that runs on past the morning stays in one piece, unless it takes six hours more.</summary>
    static IEnumerable<List<Note>> Days(IEnumerable<Note> notes, TimeZoneInfo zone)
    {
        var day = new List<Note>();
        var on = new HashSet<string>();
        foreach (var n in notes)
        {
            if (day.Count > 0 && DayOf(n.T, zone) > DayOf(day[0].T, zone) && (on.Count == 0 || n.K == Start || DayOf(n.T.AddHours(-6), zone) > DayOf(day[0].T, zone)))
            {
                yield return day;
                // Whoever is still on is on in the new day too.
                day = n.K == Start ? [] : [.. on.Select(who => new Note(n.T, Join, who))];
                if (n.K == Start) on.Clear();
            }
            day.Add(n);
            if (n.K == Join) on.Add(n.Who!);
            else if (n.K == Leave) on.Remove(n.Who!);
            else if (n.K is Start or Stop or Crash) on.Clear();
        }
        if (day.Count > 0) yield return day;
    }

    static Chapter? Tell(List<Note> day, TimeZoneInfo zone, Dictionary<string, DateTime> seen, HashSet<string> done, Queue<string> titles, int number, DateTime? until)
    {
        var open = new Dictionary<string, DateTime>();
        var on = new Dictionary<string, List<DateTime[]>>();
        var beats = new List<Beat>();
        var last = day[^1].T;

        void Close(string who, DateTime t)
        {
            if (!open.Remove(who, out var from)) return;
            on[who].Add([from, t > from ? t : from]);
            seen[who] = t;
        }
        Beat? Recent(string kind, DateTime t, TimeSpan within) => beats.FindLast(b => b.K == kind && t - b.T <= within);
        void Change(Beat old, Beat now) => beats[beats.LastIndexOf(old)] = now;

        for (var i = 0; i < day.Count; i++)
        {
            var n = day[i];
            var who = n.Who ?? "";
            // Someone the notes only mention later was there from then on: their join got lost.
            if (n.K is Death or Advancement && !open.ContainsKey(who)) Enter(who, n.T);
            switch (n.K)
            {
                case Join: Enter(who, n.T); break;
                case Leave:
                    var wasOn = open.ContainsKey(who);
                    Close(who, n.T);
                    if (wasOn && open.Count == 0 && on.Count > 1) beats.Add(new(n.T, "end", [who]));
                    break;
                case Start or Stop or Crash:
                    // Nobody is on when it starts: it ended without a word, and the note before is the last that's known.
                    foreach (var p in open.Keys.ToList()) Close(p, n.K == Start && i > 0 ? day[i - 1].T : n.T);
                    if (n.K != Crash || on.Count == 0) break;
                    if (Recent("crash", n.T, TimeSpan.FromHours(3)) is { } c) Change(c, c with { Count = c.Count + 1 });
                    else beats.Add(new(n.T, "crash", []));
                    break;
                case Death when n is { Pvp: true, By: { } killer }:
                    if (beats.FindLast(b => b.K == "pvp" && b.Who[0] == who && b.By == killer && n.T - b.T <= SameSpree) is { } duel) Change(duel, duel with { Count = duel.Count + 1 });
                    else beats.Add(new(n.T, "pvp", [who], By: killer, First: done.Add("pvp")));
                    break;
                case Death:
                    var cause = Cause(n.Text);
                    if (beats.FindLast(b => b.K == "death" && b.Who[0] == who && b.What == cause && b.By == n.By && n.T - b.T <= SameSpree) is { } again) Change(again, again with { Count = again.Count + 1 });
                    else beats.Add(new(n.T, "death", [who], cause, n.By, First: done.Add("death")));
                    break;
                case Advancement when n.Text is { } goal:
                    var first = done.Add("goal " + goal);
                    if (Weight(goal, n.Big) > 0 && first) beats.Add(new(n.T, "goal", [who], goal, First: true));
                    else if (beats.FindLast(b => b.K == "goal" && b.What == goal) is { } same && !same.Who.Contains(who)) Change(same, same with { Who = [.. same.Who, who] });
                    else if (Recent("goals", n.T, SameSpree) is { } some) Change(some, some with { Who = [.. some.Who.Union([who])], Count = some.Count + 1 });
                    else beats.Add(new(n.T, "goals", [who], goal));
                    break;
            }
        }
        foreach (var p in open.Keys.ToList()) Close(p, until is { } u && u > last && DayOf(u, zone) == DayOf(day[0].T, zone) ? u : last);
        if (on.Count == 0) return null;

        void Enter(string who, DateTime t)
        {
            if (!open.TryAdd(who, t)) return;
            var today = on.ContainsKey(who);
            if (!today) on[who] = [];
            if (today) return; // back after a break: the bars show it
            if (!seen.TryGetValue(who, out var before) && number > 1) beats.Add(new(t, "new", [who], First: true));
            else if (before != default && (t - before).TotalDays >= 7) beats.Add(new(t, "back", [who], Count: (int)(t - before).TotalDays));
            else if (Recent("arrive", t, Together) is { } a) Change(a, a with { Who = [.. a.Who, who] });
            else beats.Add(new(t, "arrive", [who]));
            seen[who] = t;
        }

        var deaths = day.Where(n => n.K == Death).ToList();
        var players = on.Select(p => new Player(p.Key, (int)Math.Round(p.Value.Sum(x => (x[1] - x[0]).TotalMinutes)), p.Value,
            deaths.Count(d => d.Who == p.Key), day.Count(n => n.K == Advancement && n.Who == p.Key))).OrderByDescending(p => p.Minutes).ToList();
        var minutes = Played(on.Values.SelectMany(x => x));
        var (title, a1, b1) = Name(day, beats, players, minutes, number, titles);
        titles.Enqueue(title);
        if (titles.Count > 3) titles.Dequeue();
        return new(number, DayOf(day[0].T, zone), title, a1, b1, minutes, players, Shorten(beats));
    }

    /// <summary>Minutes with at least one player on.</summary>
    static int Played(IEnumerable<DateTime[]> sessions)
    {
        var (sum, end) = (0.0, DateTime.MinValue);
        foreach (var s in sessions.OrderBy(s => s[0]))
        {
            if (s[1] <= end) continue;
            sum += (s[1] - (s[0] > end ? s[0] : end)).TotalMinutes;
            end = s[1];
        }
        return (int)Math.Round(sum);
    }

    /// <summary>What the day was about: the biggest thing in it, but not the same small thing three days in a row.</summary>
    static (string, string?, string?) Name(List<Note> day, List<Beat> beats, List<Player> players, int minutes, int number, Queue<string> before)
    {
        var all = new List<(int Weight, string Title, string? A, string? B)> { (0, "quiet", null, null) };
        foreach (var b in beats)
            all.Add(b.K switch
            {
                "goal" => (Weight(b.What!, day.Any(n => n.Big && n.Text == b.What)), "goal", b.Who[0], b.What),
                "new" => (56, "new", b.Who[0], null),
                "pvp" => (b.Count >= 3 ? 54 : 34, "rivals", b.By, b.Who[0]),
                "death" when b.Count >= 3 => (48, "again", b.Who[0], b.What),
                "crash" => (b.Count >= 2 ? 44 : 22, "crashes", null, null),
                _ => default,
            });
        if (number == 1) all.Add((58, "start", players[0].Name, null));
        if (players.Sum(p => p.Deaths) is >= 8) all.Add((46, "rough", null, null));
        if (minutes >= 300) all.Add((42, "long", null, null));
        if (players.Count == 1) all.Add((18, "alone", players[0].Name, null));
        var best = all.Where(x => x.Title != null).MaxBy(x => x.Weight - (x.Title != "goal" && before.Contains(x.Title) ? 25 : 0));
        return (best.Title, best.A, best.B);
    }

    /// <summary>A day with hundreds of things keeps its first and biggest ones.</summary>
    static List<Beat> Shorten(List<Beat> beats)
    {
        static int Rank(Beat b) => b.K switch { "goal" => 5, "new" or "pvp" => 4, "crash" or "back" or "end" => 3, _ => b.First ? 3 : b.Count > 1 ? 2 : 1 };
        return beats.Count <= MaxBeats ? beats : [.. beats.Select((b, i) => (b, i)).OrderByDescending(x => Rank(x.b)).ThenBy(x => x.i).Take(MaxBeats).OrderBy(x => x.i).Select(x => x.b)];
    }

    /// <summary>
    /// What a death was, from the game's own sentence: fall, lava, fire, water, hunger, blast, void, cold, thorns, stuck, magic,
    /// shot, slain or other. The sentence itself isn't used, because an item's or a pet's name in it is somebody's own words.
    /// </summary>
    internal static string Cause(string? text) => text == null ? "other" : Causes().Match(text) is { Success: true } m ? m.Groups.Keys.First(k => !char.IsDigit(k[0]) && m.Groups[k].Success) : "other";

    [GeneratedRegex(@"^\S+ (?:(?<void>fell out of the world|didn't want to live in the same world|left the confines)|(?<lava>tried to swim in lava|discovered the floor was lava|walked into the danger zone)|(?<fall>fell |hit the ground|was doomed to fall|experienced kinetic)|(?<fire>burned|was burn|went up in flames|walked into fire)|(?<water>drowned)|(?<hunger>starved)|(?<blast>blew up|was blown up|went off with a bang)|(?<cold>froze|was frozen)|(?<thorns>was pricked|walked into a cactus|was poked|was impaled on)|(?<stuck>suffocated|was squ)|(?<magic>was killed by magic|was killed by even more magic|withered|was struck by)|(?<shot>was shot|was pummeled|was fireballed|was impaled by|was skewered)|(?<slain>was slain|was killed|was stung))")]
    private static partial Regex Causes();
}

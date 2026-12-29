using System.Collections.Concurrent;
using HostPilot.Core;

namespace HostPilot;

/// <summary>
/// What a friend who only plays sees of a server: who's on, how to join, the story, their own numbers and the week's.
/// Never the chat, the console, keys and passwords, where anyone is, or anything about the PC. Read from the disk once
/// in a while however many friends have the page open, so it costs the game nothing.
/// </summary>
public static class FriendPage
{
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);
    sealed record Read(DateTime At, string? Address, List<Invite.Step> Steps, List<Story.Chapter> Book, List<Leaderboards.Table> Boards);
    static readonly ConcurrentDictionary<string, Read> _read = new();
    static readonly SemaphoreSlim _one = new(1, 1);

    public static object Card(ServerInstance s) => new
    {
        s.Id, s.Config.Name, game = s.Game.Id, minecraft = s.IsMinecraft, s.Players,
        State = s.Asleep ? "sleeping" : s.State.ToString().ToLowerInvariant(),
    };

    public static async Task<object> ReadAsync(ServerInstance s, People.Person who)
    {
        var r = await LoadAsync(s);
        Leaderboards.Place? Mine(string board) => who.Player == null ? null : r.Boards.Find(b => b.Id == board)?.Ever.Find(p => p.Name.Equals(who.Player, StringComparison.OrdinalIgnoreCase));
        var played = Mine("time");
        return new
        {
            r.Address, r.Steps, Version = s.IsMinecraft ? s.Config.McVersion : null,
            // The newest is sent whole; the others when they're opened.
            Last = r.Book.LastOrDefault(), Chapters = r.Book.Select(c => new { c.N, c.Day, c.Title, c.A, c.B }),
            Player = who.Player,
            You = played == null ? null : new { Minutes = Minutes(played), Goals = Leaderboards.Advancements(s, played.Uuid), Deaths = Mine("deaths")?.Value ?? 0 },
            Week = (r.Boards.Find(b => b.Id == "time")?.Week ?? []).Take(8).Select(p => new { p.Name, Minutes = Minutes(p), Me = who.Player != null && p.Name.Equals(who.Player, StringComparison.OrdinalIgnoreCase) }),
        };
    }

    public static async Task<Story.Chapter> ChapterAsync(ServerInstance s, string day) =>
        (await LoadAsync(s)).Book.Find(c => c.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) == day) ?? throw new KeyNotFoundException("That chapter isn't in the book any more.");

    static long Minutes(Leaderboards.Place p) => p.Value / 1200; // the game counts 20 times a second

    static async Task<Read> LoadAsync(ServerInstance s)
    {
        if (_read.TryGetValue(s.Dir, out var kept) && DateTime.UtcNow - kept.At < Fresh) return kept;
        await _one.WaitAsync();
        try
        {
            if (_read.TryGetValue(s.Dir, out kept) && DateTime.UtcNow - kept.At < Fresh) return kept;
            var (address, steps) = await JoinAsync(s);
            return _read[s.Dir] = await Task.Run(() => new Read(DateTime.UtcNow, address, steps, s.IsMinecraft ? Storyteller.Book(s) : [], s.IsMinecraft ? Leaderboards.Read(s, null, 1000) : []));
        }
        finally { _one.Release(); }
    }

    /// <summary>For the tests: look again.</summary>
    internal static void Forget() => _read.Clear();

    /// <summary>The steps of an invite, without what only the host should hand out: network keys, passwords and other addresses.</summary>
    static async Task<(string?, List<Invite.Step>)> JoinAsync(ServerInstance s)
    {
        var f = await Invite.FactsAsync(s);
        if (Invite.Missing(f) != null) return (null, []);
        return (f.SyncAddress ?? f.Address, Safe(f));
    }

    internal static List<Invite.Step> Safe(Invite.Facts f)
    {
        var steps = Invite.Steps(f with { Key = null, Password = null, Map = null, HomeAddress = null, Others = [], File = null });
        if (f.Password is { Length: > 0 }) steps.Add(new("Type the password", "The server asks for it when you join. Ask the host for it."));
        return steps;
    }
}

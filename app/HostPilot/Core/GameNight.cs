using System.Text.Json;

namespace HostPilot.Core;

/// <summary>
/// The game night the host planned: which server, when, and who's coming. HostPilot makes a backup, starts the server
/// a few minutes early, keeps it awake and says when it starts. One at a time, for any game; it can come back every week.
/// It never starts a world that's a friend's turn, and never twice: a host who stops it that evening has it stopped.
/// </summary>
public sealed class GameNight(ServerManager mgr, string? file = null)
{
    public static readonly TimeSpan BackupEarly = TimeSpan.FromMinutes(15), StartEarly = TimeSpan.FromMinutes(10), Lasts = TimeSpan.FromHours(1);
    /// <summary>The PC doesn't fall asleep in the hour before. HostPilot can't wake one that already did.</summary>
    static readonly TimeSpan AwakeEarly = TimeSpan.FromHours(1);

    public sealed class Plan
    {
        public string Server { get; set; } = "";
        /// <summary>On this PC's clock, so 20:00 stays 20:00 when the clocks change.</summary>
        public DateTime At { get; set; }
        public bool Weekly { get; set; }
        /// <summary>Who said they're coming, or not, by their id in <see cref="People"/>.</summary>
        public Dictionary<string, bool> Answers { get; set; } = [];
        /// <summary>1 backed up, 2 started, 3 told everyone.</summary>
        public int Done { get; set; }
        /// <summary>Why it isn't going as planned, for the host.</summary>
        public string? Problem { get; set; }
    }

    sealed class Saved { public Plan? Next { get; set; } }

    readonly object _gate = new();
    readonly string _file = file ?? Path.Combine(Paths.Root, "gamenight.json");
    bool _read;
    Plan? _plan;
    int _busy;

    /// <summary>What's planned, or null.</summary>
    public Plan? Next
    {
        get
        {
            lock (_gate)
            {
                if (_read) return _plan;
                _read = true;
                try { _plan = Json.ReadOrSetAside<Saved>(_file)?.Next is { Server.Length: > 0, Answers: not null } p ? p : null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { ServerManager.NoteProblem($"The planned game night: {e.Message}"); }
                return _plan;
            }
        }
    }

    void Set(Plan? plan)
    {
        lock (_gate)
        {
            (_plan, _read) = (plan, true);
            Json.Write(_file, new Saved { Next = plan });
        }
        Tell();
    }

    /// <summary>Changes the plan, unless the host made another one meanwhile.</summary>
    bool Change(Plan p, Action<Plan> change)
    {
        lock (_gate)
        {
            if (Next != p) return false;
            change(p);
            Json.Write(_file, new Saved { Next = p });
        }
        Tell();
        return true;
    }

    void Tell() => mgr.Hub.Broadcast(new { t = "night", night = View() });

    // ---------- planning ----------

    public void Make(string server, string? at, bool weekly, DateTime now)
    {
        var s = mgr.All.FirstOrDefault(x => x.Id == server && !x.Config.Trial) ?? throw new InvalidOperationException("Pick what you're playing.");
        if (!DateTime.TryParseExact(at, "yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var when))
            throw new InvalidOperationException("Pick a day and a time.");
        if (when <= now) throw new InvalidOperationException("That time has passed. Pick a later one.");
        if (when > now.AddDays(60)) throw new InvalidOperationException("Pick a day in the next two months.");
        // The same evening an hour later is still the same evening: what friends said still counts.
        var answers = Next is { } old && old.Server == s.Id && old.At.Date == when.Date ? new Dictionary<string, bool>(old.Answers) : [];
        Set(new Plan { Server = s.Id, At = when, Weekly = weekly, Answers = answers });
    }

    public void Cancel() => Set(null);

    /// <summary>A friend says whether they're coming, from their own page.</summary>
    public void Answer(People.Person who, bool coming)
    {
        if (Next is not { } p || !who.Sees(p.Server) || !Change(p, x => x.Answers = new(x.Answers) { [who.Id] = coming }))
            throw new InvalidOperationException("That game night isn't planned any more.");
    }

    /// <summary>For the host's panel, or for a friend when <paramref name="who"/> is given: null when it isn't about a server they see.</summary>
    public object? View(People.Person? who = null)
    {
        if (Next is not { } p || mgr.All.FirstOrDefault(x => x.Id == p.Server) is not { } s || who?.Sees(p.Server) == false) return null;
        var friends = (mgr.People?.Names(p.Server) ?? []).ToLookup(f => p.Answers.TryGetValue(f.Id, out var yes) ? yes ? 1 : 0 : -1);
        List<string> Named(int said) => [.. friends[said].Where(f => f.Id != who?.Id).Select(f => f.Name)];
        return new
        {
            Server = s.Id, s.Config.Name, At = new DateTimeOffset(DateTime.SpecifyKind(p.At, DateTimeKind.Local)).ToUnixTimeMilliseconds(), p.Weekly, p.Done,
            Coming = Named(1), Away = Named(0), Open = Named(-1),
            Problem = who == null ? p.Problem : null, Mine = who != null && p.Answers.TryGetValue(who.Id, out var mine) ? mine : (bool?)null,
        };
    }

    // ---------- the evening itself ----------

    /// <summary>The server stays up around the start, also while nobody is on yet.</summary>
    public bool Holds(ServerInstance s, DateTime now) => Next is { } p && p.Server == s.Id && now >= p.At - BackupEarly && now < p.At + Lasts;

    /// <summary>The PC stays awake from an hour before.</summary>
    public bool KeepsAwake(DateTime now) => Next is { } p && now >= p.At - AwakeEarly && now < p.At + Lasts;

    /// <summary>Looks once a minute. What was missed (HostPilot was just opened) is done now, as long as it's still that evening.</summary>
    public async Task MinuteAsync(DateTime now)
    {
        if (Next is not { } p || now < p.At - BackupEarly || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (mgr.All.FirstOrDefault(x => x.Id == p.Server) is not { } s) { Set(null); return; }
            if (now >= p.At + Lasts) { Over(p, now); return; }
            if (p.Done < 2 && s.Turn is { Mine: false } turn)
            {
                Trouble(s, p, turn.NotNow); // the friend may still send it back in time
                return;
            }
            if (p.Done < 1)
            {
                string? problem = null;
                if (s.IsMinecraft || s.Game.SaveDir != null)
                    try { await Backups.CreateAsync(s, "before-game-night"); }
                    catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { problem = $"The backup didn't work: {e.Message}"; }
                if (!Change(p, x => (x.Done, x.Problem) = (1, problem))) return;
            }
            if (p.Done < 2 && now >= p.At - StartEarly)
            {
                if (s.Work != null || s.State == ServerState.Stopping) return; // busy: the next minute
                if (s.State is not (ServerState.Running or ServerState.Starting)) await s.StartAsync();
                var up = s.State is ServerState.Running or ServerState.Starting;
                if (!Change(p, x => { x.Done = 2; if (up) x.Problem = null; })) return;
                if (!up) Trouble(s, p, s.Error ?? "The server didn't start.");
                else s.AppendLog(["[HostPilot] Ready for the game night."]);
            }
            if (p.Done == 2 && now >= p.At && s.State == ServerState.Running)
            {
                if (s.IsMinecraft)
                    try { await s.SendChatAsync("Game night starts now. Have fun!", null); }
                    catch (InvalidOperationException) { return; } // still loading the world: the next minute
                if (Change(p, x => x.Done = 3)) await Upkeep.DiscordAsync(s, "🌙 Game night starts now. Come and join!");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { ServerManager.NoteProblem($"Game night: {e.Message}"); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    void Trouble(ServerInstance s, Plan p, string why)
    {
        if (p.Problem == why || !Change(p, x => x.Problem = why)) return;
        s.AppendLog([$"[HostPilot] Game night: {why}"]);
        Notices.Tell($"night:{s.Id}", $"Game night on {s.Config.Name}", why, TimeSpan.FromMinutes(30));
    }

    void Over(Plan p, DateTime now)
    {
        if (!p.Weekly) { Set(null); return; }
        var next = p.At;
        while (next <= now) next = next.AddDays(7);
        Set(new Plan { Server = p.Server, At = next, Weekly = true });
    }
}

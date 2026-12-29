using System.Collections.Concurrent;

namespace HostPilot.Core;

/// <summary>All servers, plus background jobs (create, import, downloads) that report progress live.</summary>
public sealed class ServerManager
{
    readonly ConcurrentDictionary<string, ServerInstance> _servers = new();
    readonly ConcurrentDictionary<string, Job> _jobs = new();
    public Hub Hub { get; }
    /// <summary>The planned game night, if there is one.</summary>
    public GameNight Night { get; }
    /// <summary>The friends and helpers the host added; null in a HostPilot without the phone panel.</summary>
    public People? People { get; set; }

    public sealed class Job
    {
        public string Id { get; } = Guid.NewGuid().ToString("n")[..8];
        public string Title { get; init; } = "";
        readonly List<string> _lines = [];
        /// <summary>A copy: the work goes on adding lines while this is being sent.</summary>
        public List<string> Lines { get { lock (_lines) return [.. _lines]; } }
        internal void Add(string line) { lock (_lines) _lines.Add(line); }
        public bool Done { get; set; }
        public string? Error { get; set; }
        public string? Result { get; set; }
    }

    public ServerManager(Hub hub)
    {
        Hub = hub;
        Night = new(this);
        foreach (var dir in Directory.GetDirectories(Paths.Servers))
            if (File.Exists(Path.Combine(dir, ServerConfig.FileName)))
            {
                // One server whose files can't be read is left out, not the reason HostPilot won't open.
                try
                {
                    var s = Add(dir);
                    s.TryReattach();
                    if (s.Config.Trial) { _ = DropAsync(s); continue; } // HostPilot was closed in the middle of a test
                    if (s.Config.Asleep && !s.IsRunning) s.Sleep();
                    if (s.TakeWasOn() && !s.Asleep) _wasOn.Add(s);
                }
                catch (Exception e) { NoteProblem($"Left out {Path.GetFileName(dir)}: {e.Message}"); }
            }
        BotPlayer.Reattach(this);
        _ = SampleLoop();
    }

    readonly List<ServerInstance> _wasOn = [];

    /// <summary>
    /// Starts the servers that were on when the PC went down, one after the other: each needs the processor to itself
    /// for a moment. One that can't start yet (a drive or the network still waking up) gets a second try.
    /// </summary>
    public async Task StartAgainAsync(TimeSpan wait)
    {
        List<ServerInstance> all = [.. _wasOn];
        _wasOn.Clear();
        if (all.Count == 0) return;
        await Task.Delay(wait);
        foreach (var second in new[] { false, true })
        {
            foreach (var s in all.Where(s => !s.IsRunning && !s.Asleep && _servers.ContainsKey(s.Id)).ToList())
            {
                s.AppendLog(["[HostPilot] This server was on when the PC went down: starting it again."]);
                await s.StartAsync();
                for (var i = 0; i < 90 && s.State == ServerState.Starting; i++) await Task.Delay(2000);
            }
            all.RemoveAll(s => s.IsRunning || s.Error == null); // no error: started, or someone stopped it meanwhile
            if (second)
                foreach (var s in all) Notices.Tell($"back:{s.Id}", $"{s.Config.Name} didn't come back", s.Error!, TimeSpan.Zero);
            if (all.Count == 0 || second) return;
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>Windows is shutting down: every server saves and stops now, and is remembered as on.</summary>
    public Task PcShutsDownAsync()
    {
        ServerInstance.PcEnding = true;
        return Task.WhenAll(_servers.Values.Where(s => s.IsRunning).Select(s => s.StopAsync()));
    }

    internal static string ProblemLog => Path.Combine(Paths.Root, "problems.log");
    static readonly object ProblemGate = new();

    /// <summary>problems.log in HostPilot's folder: what went wrong, and what was skipped so the rest could keep going.</summary>
    public static void NoteProblem(string line)
    {
        try
        {
            lock (ProblemGate)
            {
                var log = new FileInfo(ProblemLog);
                if (log.Exists && log.Length > 512 * 1024) File.WriteAllLines(ProblemLog, File.ReadAllLines(ProblemLog)[^500..]);
                File.AppendAllText(ProblemLog, $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)} {line.ReplaceLineEndings(" ")}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public IEnumerable<ServerInstance> All => _servers.Values.OrderBy(s => s.Config.Name, StringComparer.OrdinalIgnoreCase);

    public ServerInstance Get(string id) =>
        _servers.TryGetValue(id, out var s) ? s : throw new KeyNotFoundException($"No server '{id}'.");

    public ServerInstance Add(string dir)
    {
        var s = new ServerInstance(dir, Hub) { Sibling = id => _servers.GetValueOrDefault(id), Expected = x => Night.Holds(x, DateTime.Now) };
        _servers[s.Id] = s;
        s.Push();
        return s;
    }

    /// <summary>Every port the servers here use, also while they're off.</summary>
    public HashSet<int> TakenPorts() =>
        _servers.Values.SelectMany(s => s.Ports.Select(p => p.port).Concat(s.IsMinecraft ? Extras.Every(s.Config).Select(p => p.port) : [])).ToHashSet();

    /// <summary>A free port for a new server of this game, past every port the other servers use (also while they're off).</summary>
    public int FreePort(string? game)
    {
        var g = Games.Get(game);
        var taken = TakenPorts();
        for (var p = g.DefaultPort; p < g.DefaultPort + 1000; p++)
            if (g.Ports.All(gp => !taken.Contains(p + gp.Offset)
                                  && (gp.Proto == "udp" ? Net.UdpPortFree(p + gp.Offset) : Net.PortFree(p + gp.Offset))))
                return p;
        return g.DefaultPort + g.Ports.Max(p => p.Offset) + 1;
    }

    /// <summary>Moves the server folder to the Recycle Bin (on Linux to HostPilot's own "removed" folder, for 30 days), so a mistake can be undone.</summary>
    public void Delete(string id)
    {
        var s = Get(id);
        if (s.IsRunning) throw new InvalidOperationException("Stop the server before deleting it.");
        var hold = s.Retire(); // kept for good once it's gone: nothing may start it from the Recycle Bin
        try
        {
            Lobby.Forget(s);
#if LINUX
            PutAside(s.Dir);
#else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(s.Dir,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
#endif
        }
        catch
        {
            hold.Dispose();
            if (s.Config.Asleep) s.Sleep();
            throw;
        }
        SharedKeys.Forget(id);
        _servers.TryRemove(id, out _);
        Hub.Broadcast(new { t = "deleted", id });
    }

    /// <summary>Deletes a <see cref="Trial"/> copy for good. Nothing else goes this way.</summary>
    internal void Discard(string id)
    {
        if (Get(id) is not { Config.Trial: true } s) throw new InvalidOperationException("That isn't a test copy.");
        _ = s.Retire(); // nothing may start it any more
        Files.TryDeleteFolder(s.Dir); // or the next start of HostPilot does
        _servers.TryRemove(id, out _);
        Hub.Broadcast(new { t = "deleted", id });
    }

    async Task DropAsync(ServerInstance s)
    {
        try
        {
            await s.StopAsync();
            Discard(s.Id);
        }
        catch (Exception e) { NoteProblem($"Clearing {s.Id}: {e.Message}"); }
    }

    static string Removed => Path.Combine(Paths.Root, "removed");
    const string RemovedAt = "yyyyMMdd-HHmmss";

    internal static void PutAside(string dir)
    {
        Directory.CreateDirectory(Removed);
        var at = DateTime.UtcNow.ToString(RemovedAt, System.Globalization.CultureInfo.InvariantCulture);
        Directory.Move(dir, Path.Combine(Removed, $"{at}-{Path.GetFileName(Path.TrimEndingDirectorySeparator(dir))}"));
        ClearRemoved(DateTime.UtcNow);
    }

    /// <summary>Deletes servers that were removed more than 30 days ago. A folder without HostPilot's date in its name isn't touched.</summary>
    internal static void ClearRemoved(DateTime now)
    {
        if (!Directory.Exists(Removed)) return;
        foreach (var dir in Directory.GetDirectories(Removed))
        {
            var name = Path.GetFileName(dir);
            if (name.Length <= RemovedAt.Length || !DateTime.TryParseExact(name[..RemovedAt.Length], RemovedAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) || now - at < TimeSpan.FromDays(30)) continue;
            try { Directory.Delete(dir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { NoteProblem($"Clearing {name}: {e.Message}"); }
        }
    }

    public IEnumerable<Job> Jobs => _jobs.Values;

    /// <summary>Run work in the background; its progress lines stream to the panel.</summary>
    public Job RunJob(string title, Func<IProgress<string>, Task<string?>> work)
    {
        var job = new Job { Title = title };
        _jobs[job.Id] = job;
        var progress = new Lines(line =>
        {
            job.Add(line);
            Hub.Broadcast(new { t = "job", job });
        });
        Hub.Broadcast(new { t = "job", job });
        _ = Task.Run(async () =>
        {
            try { job.Result = await work(progress); }
            catch (Exception e)
            {
                job.Error = e.Message;
                NoteProblem($"{title}: {e.Message}");
            }
            job.Done = true;
            Hub.Broadcast(new { t = "job", job });
            await Task.Delay(TimeSpan.FromMinutes(5));
            _jobs.TryRemove(job.Id, out _);
        });
        return job;
    }

    bool _statsBusy = true; // the first round always reports

    async Task SampleLoop()
    {
        var tick = 0;
        while (true)
        {
            await Task.Delay(2000);
            tick++;
            try { await RoundAsync(tick); }
            catch (Exception e) { if (tick % 30 == 0 || e.Message != _lastTrouble) NoteProblem($"Every two seconds: {_lastTrouble = e.Message}"); }
        }
    }

    string? _lastTrouble;

    async Task RoundAsync(int tick)
    {
        {
            SystemInfo.SampleCpu();
            _ = DiscordBot.PresenceAsync();
            if (tick % 15 == 0 && (ThisPc.ShouldStayAwake(AppSettings.Now.KeepAwake, _servers.Values) || Night.KeepsAwake(DateTime.Now))) ThisPc.StayAwake();
            if (tick % 30 == 0) _ = Night.MinuteAsync(DateTime.Now);
            if (tick % 30 == 0) Notices.CheckDisks([Paths.Root, .. _servers.Values.Select(s => s.Dir)]);
            if (tick % 30 == 0)
                foreach (var s in _servers.Values)
                {
                    _ = Upkeep.MinuteAsync(s, DateTime.Now);
                    if (s.Shared is { } shared) _ = shared.MinuteAsync();
                }
            // Only while a server runs: no point starting tailscale.exe every 30 s for an idle tray icon.
            if (tick % 150 == 0) foreach (var s in _servers.Values) _ = Community.TendAsync(s); // every 5 minutes
            if (tick % 15 == 1 && Tailscale.Installed && _servers.Values.Any(s => s.IsRunning))
            {
                try
                {
                    var ts = await Tailscale.StatusAsync(fresh: true);
                    foreach (var s in _servers.Values) _ = s.Link?.PushSettingsAsync(force: false); // new friends' devices
                    // Anyone playing through a relay: keep punching until it's direct (relays are where the lag comes from).
                    foreach (var p in _servers.Values.SelectMany(s => s.Link?.Players.Values ?? Enumerable.Empty<LinkSession.Player>()))
                        if (System.Net.IPAddress.TryParse((string?)p.Info?["ip"], out var addr) // Java writes IPv6 in full; Tailscale shortens it
                            && ts?.ByIp.TryGetValue(addr.ToString(), out var peer) == true && !peer.Direct)
                            Tailscale.NudgeDirect(addr.ToString());
                }
                catch (Exception e) { NoteProblem($"Tailscale check: {e.Message}"); }
            }
            // The Bot is an extra: nothing it does may stop this loop (sampling, sleep, backups, schedules).
            try
            {
                await BotPlayer.GuardMemoryAsync();
                await BotPlayer.TendAsync(_servers.Values);
            }
            catch (Exception e) { _servers.Values.FirstOrDefault(s => s.Config.Bot)?.AppendLog([$"[HostPilot] Bot: {e.Message}"]); }
            // An error on one server must not end this loop: it also runs sleep, backups and schedules for every server.
            foreach (var s in _servers.Values)
                try
                {
                    s.Sample();
                    _ = s.CheckIdleAsync();
                    if (tick % 15 == 0) _ = s.RefreshPlayersAsync(); // catch joins the log missed
                    if (tick % 300 == 0 && s.Link is { } link) // every 10 minutes
                        foreach (var p in link.Players.Values) s.Snapshots.Take(p.Uuid, p.Name, "auto", p.Inv, p.Ender, null);
                }
                catch (Exception e) { s.AppendLog([$"[HostPilot] {e.Message}"]); }
            // With every server stopped the numbers stay at zero: say so once, not every 2 s while the window is open.
            var busy = _servers.Values.Any(s => s.Cpu > 0 || s.RamMb > 0);
            if (busy || _statsBusy)
                Hub.Broadcast(new
                {
                    t = "stats",
                    stats = _servers.Values.Select(s => new { s.Id, Cpu = Math.Round(s.Cpu, 1), s.RamMb }),
                });
            _statsBusy = busy;
        }
    }
}

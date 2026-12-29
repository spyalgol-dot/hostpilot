using System.Diagnostics;
using System.Globalization;

namespace HostPilot.Core;

public enum ServerState { Stopped, Starting, Running, Stopping, Crashed }

/// <summary>
/// One server folder and its (detached) process. For Minecraft, commands go over RCON and the console is
/// read from latest.log, so the app can quit and re-attach without touching the server. Other games (Games.cs)
/// run the same way: their own log file is the console, and they stop with Ctrl+C or their telnet console.
/// </summary>
public sealed partial class ServerInstance
{
    const int LogMax = 2000;

    public string Id { get; }
    public string Dir { get; }
    public ServerConfig Config { get; private set; }
    public ServerState State { get; internal set; } = ServerState.Stopped;
    public string? Error { get; private set; }
    public List<string> Players { get; private set; } = [];
    public double Cpu { get; private set; }
    public LinkSession? Link { get; set; }
    /// <summary>Carries over app restarts: with "every 12 hours", a PC that's on for 5 hours a day still gets its backups.</summary>
    public DateTime LastBackup { get; set; }
    /// <summary>Why the second copy of the last backup didn't work; null when it did.</summary>
    public string? BackupCopyProblem { get; set; }
    internal readonly SemaphoreSlim BackupGate = new(1, 1), CopyGate = new(1, 1);
    public Snapshots Snapshots { get; }
    public PerfHistory Performance { get; }
    /// <summary>The world this server shares with friends who host it on their own PCs; null for most servers.</summary>
    public SharedWorld? Shared { get; internal set; }
    /// <summary>Set while this server's world can be sent straight to a friend.</summary>
    public WorldSend? Sending { get; internal set; }
    /// <summary>Whose turn it is, for a world that goes back and forth with a friend; null for most servers.</summary>
    public WorldTurn? Turn { get; private set; }

    /// <summary>On disk first: a PC that's switched off right after still knows whose turn it is.</summary>
    internal void SetTurn(WorldTurn? turn)
    {
        WorldTurn.Save(Dir, turn);
        if (Error != null && Error == Turn?.NotNow) Error = null; // it was about the turn before
        Turn = turn;
        Push();
    }
    public long RamMb { get; private set; }

    readonly Hub _hub;
    readonly object _gate = new();
    readonly LinkedList<string> _log = new();
    readonly List<DateTime> _crashes = [];
    Process? _proc;
    RconClient? _rcon;
    LogTail? _tail;
    SleepListener? _sleeper;
    DateTime? _emptySince;
    volatile bool _stopRequested;
    int _startNumber;
    readonly SemaphoreSlim _preparing = new(1, 1);
    bool _readyAnnounced;
    volatile bool _restarting;
    TimeSpan _lastCpu;
    DateTime _lastSample;

    public ServerInstance(string dir, Hub hub)
    {
        Dir = dir;
        Id = Path.GetFileName(dir);
        Config = ServerConfig.Load(dir);
        _hub = hub;
        LastBackup = Backups.Newest(Id) ?? Directory.GetCreationTime(dir);
        Snapshots = new Snapshots(dir);
        Performance = new PerfHistory(dir);
        Story = new StoryNotes(dir);
        ChatLog = new LineLog(Path.Combine(dir, ".hostpilot", "chat.jsonl"));
        CommandLog = new LineLog(Path.Combine(dir, ".hostpilot", "commands.jsonl"));
        try { Recover(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Error = e.Message; } // tried again before it starts
        Shared = SharedWorld.Load(this);
        Turn = WorldTurn.Load(dir);
        Asks = new JoinAsks(this);
        Scripts = new ScriptHost(this);
        Scripts.LoadAll();
    }

    /// <summary>Puts the world back when the PC was switched off in the middle of a restore, or while a shared world was being swapped.</summary>
    void Recover()
    {
        Backups.Recover(this);
        WorldFiles.Recover(this);
    }

    public ScriptHost Scripts { get; }
    /// <summary>People who were turned away because they aren't on the list, waiting for an answer.</summary>
    public JoinAsks Asks { get; }

    /// <summary>
    /// Where Paper's family used to keep the Nether and the End: in folders beside the world, with the name plain
    /// Minecraft gives that folder inside the world. Empty for every other server.
    /// </summary>
    public List<(string beside, string inside)> DimensionsBesideWorld() => !IsMinecraft ? [] :
        new[] { (WorldDir + "_nether", "DIM-1"), (WorldDir + "_the_end", "DIM1") }
            .Select(d => (beside: Path.Combine(d.Item1, d.Item2), inside: d.Item2)).Where(d => Directory.Exists(d.beside)).ToList();

    string PidFile => Path.Combine(Dir, ".hostpilot.pid");
    /// <summary>There while the server is meant to be on. Still there when HostPilot opens: the PC went down with it.</summary>
    string OnMark => Path.Combine(Dir, ".hostpilot", "was-on");
    /// <summary>HostPilot started it only to see whether it works (SafeChange), and handles a crash itself.</summary>
    internal bool Trying { get; set; }
    /// <summary>Whether friends are due (a planned game night): then it doesn't fall asleep before they come.</summary>
    internal Func<ServerInstance, bool> Expected { get; set; } = _ => false;
    /// <summary>In the middle of a <see cref="SafeChange"/>: a shared world stays with this PC until that's over.</summary>
    internal bool Changing { get; private set; }
    /// <summary>Marks the start of a <see cref="SafeChange"/>; false when one is on already.</summary>
    internal bool BeginChange()
    {
        lock (_gate) return !Changing && (Changing = true);
    }
    internal void EndChange()
    {
        lock (_gate) Changing = false;
    }
    /// <summary>When the schedule was last looked at, so a minute that comes late doesn't skip anything.</summary>
    internal DateTime? ScheduleSeen { get; set; }
    /// <summary>Windows is shutting down: servers that stop now were on, and none restarts.</summary>
    internal static volatile bool PcEnding;

    /// <summary>Whether this server was on when the PC went down. Asking clears it: starting sets it again.</summary>
    internal bool TakeWasOn()
    {
        if (IsRunning || !File.Exists(OnMark)) return false;
        File.Delete(OnMark);
        return true;
    }

    void MarkOn(bool on)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OnMark)!);
        if (on) File.WriteAllText(OnMark, "");
        else File.Delete(OnMark);
    }

    /// <summary>The process runs: note its id (to find it again) and that this server is meant to be on.</summary>
    void NoteStarted(Process p)
    {
        File.WriteAllText(PidFile, $"{p.Id} {ProcessTree.Started(p)}");
        MarkOn(true);
    }

    /// <summary>
    /// Whether Windows ended the program rather than the program itself: Java's and Windows' exit codes for "the session
    /// is closing". Windows may do that before HostPilot hears about the shutdown.
    /// </summary>
    internal static bool EndedByWindows(int? code) => code is 143 or unchecked((int)0xC000013A) or unchecked((int)0x40010004);

    string PropsPath => Path.Combine(Dir, "server.properties");
    public PropertiesFile Props() => PropertiesFile.Load(PropsPath);
    public string WorldDir => IsMinecraft
        ? Path.Combine(Dir, Props().Get("level-name") ?? "world")
        : Path.Combine(Dir, Game.SaveDir ?? "");
    public bool IsRunning => _proc is { HasExited: false };

    public GameDef Game => Games.For(Config);
    public bool IsMinecraft => Game.Id == Games.Minecraft;
    /// <summary>Another server here, by ID.</summary>
    internal Func<string, ServerInstance?> Sibling { get; set; } = _ => null;
    /// <summary>
    /// Players without a Minecraft account can join, under any name they type. A server in a lobby says online-mode=false
    /// too, but the lobby has checked everyone's account before they get here.
    /// </summary>
    public bool Cracked => IsMinecraft && Config.Lobby == null && Unchecked(Props().Get("online-mode"));

    /// <summary>Minecraft takes anything but "true" as false, so "no" or "False" in the file switches the account check off too.</summary>
    internal static bool Unchecked(string? onlineMode) => onlineMode != null && !onlineMode.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The port friends connect to.</summary>
    public int Port => IsMinecraft ? Props().GetInt("server-port", 25565) : Config.GamePort;
    /// <summary>Every port the server listens on, with its protocol: what the router and tunnels need.</summary>
    public List<(int port, string proto, string what)> Ports => [.. Game.PortsFor(Port), .. IsMinecraft ? Extras.ForFriends(Config) : []];
    /// <summary>Minecraft (RCON) and the games with a console HostPilot can reach take commands; the others only start and stop.</summary>
    public bool TakesCommands => IsMinecraft || Game.Talk != GameTalk.None;
    GameSetup Setup() => new(Dir, Config.Name, Config.GamePort, Config.GamePassword, Config.MaxPlayers, Config.ConsolePort) { Secret = Config.ConsoleSecret, RamMb = Config.RamMb };

    public bool Asleep => _sleeper != null;

    public object Summary()
    {
        var p = Props();
        return new
        {
            Id, ConfigAt = Volatile.Read(ref _configAt), Shared = Shared is { } w ? new { w.Name, w.Busy, w.Problem, w.Ask, w.Conflict, w.Hosting } : null, Sending = Sending?.Now,
            Turn = Turn is { } turn ? new { turn.Mine, turn.Friend, Since = Unix(turn.Since), turn.Taken } : null,
            Config.Name, Config.McVersion, Config.Loader, Config.LoaderVersion, RamLimitMb = IsMinecraft || Game.TakesRam || Game.Id == Games.Lobby ? Config.RamMb : 0, TakesRam = Game.TakesRam, NoPassword = Game.NoPassword, CanUpdate = !IsMinecraft && Game.CanUpdate,
            Game = Game.Id, GameName = Game.Name, TakesCommands, SteamAppId = Game.SteamAppId,
            Ports = Ports.Select(x => new { x.port, x.proto, x.what }),
            CanBackup = IsMinecraft || Game.SaveDir != null,
            Needs = IsRunning ? null : Game.Missing(Dir),
            Config.Connection, Config.PublicAddress, Config.RouterPortsOpen,
            State = Asleep ? "sleeping" : State.ToString().ToLowerInvariant(), Error,
            OnSince = IsRunning ? Unix(_onSince) : null, BackupAt = Unix(Backups.NewestSeen(Id)),
            Config.SleepAfterMinutes,
            Asks = Asks.Now, AsksFirst = JoinAsks.AsksFirst(this),
            Port,
            MaxPlayers = IsMinecraft ? p.GetInt("max-players", 20) : Config.MaxPlayers,
            Cracked,
            Lobby = Config.Lobby is { } lobby && Sibling(lobby) is { } door ? new { door.Id, door.Config.Name } : null,
            Players, Cpu = Math.Round(Cpu, 1), RamMb,
            LinkSupported = LinkSetup.Supported(Config) || IsMinecraft && ConsoleLink.Works(Config),
            FromConsole = !LinkSetup.Supported(Config), // the same view, read from the server's console: no ping
            Addons = IsMinecraft ? ServerTypes.AddonDir(Config) : null, // "mods", "plugins" or null: which tab the panel shows
            Linked = Link != null,
            Link?.Perf,
            Config.Owners,
            Config.Bot,
            BotPlaying = BotPlayer.ServerId == Id,
            Copy = ServerCopy.Kind(Id, Config), Config.CopyOf,
            Icon = File.Exists(Path.Combine(Dir, "server-icon.png")) ? File.GetLastWriteTimeUtc(Path.Combine(Dir, "server-icon.png")).Ticks : 0,
        };
    }

    static long? Unix(DateTime? at) => at is { } t ? new DateTimeOffset(t).ToUnixTimeMilliseconds() : null;
    DateTime? _onSince; // when the program that runs now was started, also from before HostPilot itself restarted

    string? _work;
    /// <summary>What HostPilot is doing to this server's files right now ("restoring a backup"), or null.</summary>
    public string? Work { get { lock (_gate) return _work; } }

    /// <summary>
    /// Holds the server still while its files are replaced (a restore, an import): it can't be started, or woken by a
    /// player joining, until the returned object is disposed. Refuses while the server runs or other such work is on.
    /// </summary>
    public IDisposable Exclusive(string what)
    {
        lock (_gate)
        {
            if (IsRunning || State is ServerState.Starting or ServerState.Running or ServerState.Stopping)
                throw new InvalidOperationException("Stop the server first.");
            if (_work != null) throw new InvalidOperationException($"HostPilot is still {_work} here. Try again when that's done.");
            _work = what;
        }
        return new Held(this);
    }

    sealed class Held(ServerInstance s) : IDisposable
    {
        public void Dispose() { lock (s._gate) s._work = null; }
    }

    int _configAt = 1;
    /// <summary>Changes the settings and saves them, and lets the panel know that what it has of them is old (ConfigAt). A list or dictionary in them is replaced, never changed: others may be reading it right now.</summary>
    public void UpdateConfig(Action<ServerConfig> change)
    {
        lock (_gate)
        {
            change(Config);
            Config.Save(Dir);
            Interlocked.Increment(ref _configAt);
        }
        Push();
    }

    // ---------- lifecycle ----------

    /// <summary>After an app restart: adopt the server if the pid file still matches a live java process.</summary>
    public void TryReattach()
    {
        if (!File.Exists(PidFile)) return;
        try
        {
            var parts = File.ReadAllText(PidFile).Split(' ');
            var p = Process.GetProcessById(int.Parse(parts[0]));
            if (ProcessTree.Started(p) != parts[1])
                throw new InvalidOperationException("pid reused");
            _proc = p;
            MarkOn(true); // a HostPilot from before this existed started it
            State = ServerState.Running;
            _readyAnnounced = true; // it was up before HostPilot restarted: no second "server is up"
            Story.AlreadyUp();
            StartTail(replayTail: true); // it was already running: show recent history
            Watch(p);
            if (IsMinecraft) _ = ConnectRconAsync(p);
        }
        catch (Exception)
        {
            File.Delete(PidFile);
        }
    }

    public async Task StartAsync()
    {
        if (Shared is { } sending) await sending.PauseSendingAsync();
        if (Work is { } work)
        {
            AppendLog([$"[HostPilot] Didn't start: HostPilot is still {work}. Start it when that's done."]);
            // Woken by a player: that used up the listener, so put a fresh one there for their next try.
            if (StopSleeping())
            {
                UpdateConfig(c => c.Asleep = true);
                Sleep();
            }
            return;
        }
        StopSleeping();
        int mine;
        lock (_gate)
        {
            if (_work != null || State is ServerState.Starting or ServerState.Running or ServerState.Stopping) return;
            mine = ++_startNumber;
            State = ServerState.Starting;
            _stopRequested = false;
            Error = null;
            _readyAnnounced = false;
        }
        Push();
        await _preparing.WaitAsync(); // Stop and Start again while the first one is still downloading: never two at once
        try
        {
            CalledOff(mine);
            Recover();
            if (!IsMinecraft)
            {
                if (Game.Id == Games.Lobby) await Lobby.PrepareAsync(this, new Lines(m => AppendLog([$"[HostPilot] {m}"])));
                StartGame(mine);
                return;
            }
            if (Files.IsLocked(Path.Combine(WorldDir, "session.lock")))
                throw new InvalidOperationException("The world is already open in another program (Auto-MCS?). Stop it there first.");
            if (Turn is { Mine: false } turn) throw new InvalidOperationException(turn.NotNow);
            if (Shared is { } shared)
            {
                await shared.BeforeStartAsync();
                CalledOff(mine);
            }
            await Lobby.PrepareServerAsync(this, new Lines(m => AppendLog([$"[HostPilot] {m}"])));
            var props = Props();
            // The panel never lets these two go together, but server.properties can be changed by hand.
            if (Connections.Blocked(this, Config.RouterPortsOpen ? Connections.Router : Config.Connection) is { } open) throw new InvalidOperationException(open);
            var port = props.GetInt("server-port", 25565);
            if (!Net.PortFree(port))
                throw new InvalidOperationException($"Port {port} is already in use by another server. Change the port in Settings.");
            EnsureRcon(props);
            if (Config.ResetMapOnStart && MapPreset.SavedAt(this) != null)
                await MapPreset.ResetAsync(this, new Lines(m => AppendLog([$"[HostPilot] {m}"])));

            var major = await Versions.JavaMajorAsync(Config.McVersion);
            var java = Config.JavaPath ?? await Java.ResolveAsync(major, new Lines(s => AppendLog([$"[HostPilot] {s}"])));
            var psi = new ProcessStartInfo(java) { WorkingDirectory = Dir, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in Java.Flags(Config.RamMb, major)) psi.ArgumentList.Add(a);
            foreach (var a in Extras.JavaArgs(this)) psi.ArgumentList.Add(a);
            foreach (var a in Config.ExtraJvmArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries)) psi.ArgumentList.Add(a);
            foreach (var a in Config.LaunchArgs) psi.ArgumentList.Add(a);

            foreach (var (k, v) in Lobby.Env(this)) psi.Environment[k] = v;

            // Xms is committed the moment Java starts; running out of commit crashes OTHER running servers too.
            var (_, _, freeCommit) = SystemInfo.Memory();
            var need = Config.RamMb / 2 + 400;
            if (freeCommit < need)
                throw new InvalidOperationException(
                    $"This PC can only spare {freeCommit / 1024.0:0.0} GB of memory and this server needs about {need / 1024.0:0.0} GB to start. " +
                    "Close something, or lower this server's RAM in Settings.");

            var setupLog = new Lines(m => AppendLog([$"[HostPilot] {m}"]));
            Extras.Prepare(this, setupLog);
            Ranks.Prepare(this);
            await LinkSetup.PrepareAsync(this, setupLog);
            await Skins.PrepareAsync(this, setupLog);
            AppendLog([$"[HostPilot] Starting with Java {major}, {Config.RamMb / 1024.0:0.#} GB RAM…"]);
            StartTail(replayTail: false); // the latest.log there is the last run's: skip it; log4j replaces it and the tail rewinds
            var proc = Launch(mine, () => Process.Start(psi) ?? throw new InvalidOperationException("Java did not start."));
            // Normal on purpose: the host plays on this PC too, and above-normal let chunk bursts and GC on the
            // server steal frames from their own game. The server has spare headroom; the game client doesn't.
            try { proc.PriorityClass = ProcessPriorityClass.Normal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _ = ConnectRconAsync(proc);
            Scripts.Fire("start", _ => []);
        }
        catch (CalledOffException)
        {
            AppendLog(["[HostPilot] Stopped before it had started."]);
            if (!Changing && Shared is { } shared) _ = shared.AfterStopAsync(); // the world was fetched for nothing: let the others have it
        }
        catch (Exception e)
        {
            lock (_gate)
            {
                if (mine != _startNumber) return; // stopped by now, and perhaps started again: this one's trouble is old news
                State = ServerState.Stopped;
                Error = e.Message;
            }
            AppendLog([$"[HostPilot] Could not start: {e.Message}"]);
            Push();
            if (!Changing && Shared is { } shared) _ = shared.AfterStopAsync(); // it may have taken the world already: let the others have it
        }
        finally { _preparing.Release(); }
    }

    /// <summary>Stop was pressed while the server was still being prepared.</summary>
    sealed class CalledOffException : Exception;

    void CalledOff(int start)
    {
        lock (_gate) if (start != _startNumber) throw new CalledOffException();
    }

    /// <summary>Starts the program, unless Stop came first. From here on Stop finds a process to stop.</summary>
    Process Launch(int start, Func<Process> run)
    {
        Process p;
        lock (_gate)
        {
            if (start != _startNumber) throw new CalledOffException();
            _proc = p = run();
        }
        Quietly("Noting that the server is on", () => NoteStarted(p)); // it runs, whatever the disk says
        Watch(p);
        return p;
    }

    /// <summary>Bookkeeping that mustn't stop what comes after it.</summary>
    void Quietly(string what, Action work)
    {
        try { work(); }
        catch (Exception e) { ServerManager.NoteProblem($"{Config.Name}, {what}: {e.Message}"); }
    }

    /// <summary>Another game's server: its exe straight from the folder, in a hidden console (for Ctrl+C on stop).</summary>
    void StartGame(int start)
    {
        var game = Game;
        var exe = Path.Combine(Dir, game.Exe);
        if (game.Id == Games.Custom && game.Check(Setup()) is { } notReady) throw new InvalidOperationException(notReady);
        if (!File.Exists(exe)) throw new InvalidOperationException(game.Id == Games.Custom
            ? $"{game.Exe} isn't in the server folder. Pick the program again in Settings, under How it starts."
            : $"{game.Exe} is missing. Update the game from its Settings page.");
        if (game.Missing(Dir) is { } part) throw new InvalidOperationException(part.Why);
        foreach (var (port, proto, _) in Ports)
            if (proto == "tcp" ? !Net.PortFree(port) : !Net.UdpPortFree(port))
                throw new InvalidOperationException($"Port {port} ({proto.ToUpperInvariant()}) is already in use. Change the port in Settings, or stop whatever is using it.");
        if (game.ConsoleOnPort && (Config.ConsolePort == 0 || !Net.PortFree(Config.ConsolePort)))
            UpdateConfig(c => c.ConsolePort = Net.FreePort(8081));
        if (game.Talk is GameTalk.Rcon or GameTalk.WebRcon && string.IsNullOrEmpty(Config.ConsoleSecret))
            UpdateConfig(c => c.ConsoleSecret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
        var setup = Setup();
        if (game.Check(setup) is { } problem) throw new InvalidOperationException(problem);
        game.Prepare?.Invoke(setup);

        ProcessStartInfo psi;
        if (game.ArgLine != null || game.CaptureOutput)
        {
            // Custom servers go through cmd.exe: it runs .bat files too, and saves what the program prints for the console.
            // Ctrl+C on stop, and typed commands, reach the program, which shares cmd's hidden console.
            var line = $"\"{exe}\" {(game.ArgLine != null ? CustomServers.FillArgs(game.ArgLine, setup) : string.Join(' ', game.Args(setup).Select(a => $"\"{a}\"")))}".TrimEnd();
            if (game.CaptureOutput) line += $" > \"{Path.Combine(Dir, game.LogFile ?? CustomServers.OutputLog)}\" 2>&1";
            psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"{line}\"")
                { WorkingDirectory = Dir, UseShellExecute = false, CreateNoWindow = true };
        }
        else
        {
            psi = new ProcessStartInfo(exe) { WorkingDirectory = Dir, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in game.Args(setup)) psi.ArgumentList.Add(a);
        }
        foreach (var (k, v) in game.Env) psi.Environment[k] = v;
        AppendLog([$"[HostPilot] Starting {game.Name} on port {Port}…"]);
        StartTail(replayTail: false);
        Process proc;
        lock (ConsoleCtrl.Gate) // never while HostPilot is ignoring Ctrl+C: the server would inherit that
            proc = Launch(start, () => Process.Start(psi) ?? throw new InvalidOperationException($"{game.Name} did not start."));
        try { proc.PriorityClass = ProcessPriorityClass.Normal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _ = MarkUpLaterAsync(proc);
    }

    /// <summary>Games without a "ready" line, or whose line changed in an update: up once it has kept running a while.</summary>
    async Task MarkUpLaterAsync(Process p)
    {
        await Task.Delay(TimeSpan.FromSeconds(Game.ReadyText == null ? 60 : 180));
        if (!p.HasExited) MarkUp();
    }

    /// <summary>Another game is ready for friends: Online, and the "server is up" message once per start.</summary>
    void MarkUp()
    {
        lock (_gate)
        {
            if (State != ServerState.Starting) return;
            State = ServerState.Running;
        }
        Push();
        if (_readyAnnounced) return;
        _readyAnnounced = true;
        if (!Trying) _ = Upkeep.DiscordAsync(this, "🟢 The server is up.");
    }

    /// <summary>Asks the server to save and shut down: "stop" for Minecraft, the game's own command where it takes one (Ctrl+C while that isn't up yet), Ctrl+C for the rest.</summary>
    async Task RequestStopAsync(Process p)
    {
        if (IsMinecraft)
        {
            await SendAsync("stop");
            return;
        }
        if (Game.StopWith.Length > 0)
        {
            try
            {
                foreach (var command in Game.StopWith) await GameConsole.SendAsync(Game.Talk, Config.ConsolePort, Config.ConsoleSecret, p.Id, command);
                return;
            }
            catch (InvalidOperationException) { /* its console isn't up (still loading): Ctrl+C below */ }
        }
        if (!ConsoleCtrl.SendCtrlC(p.Id)) AppendLog(["[HostPilot] Couldn't press Ctrl+C in the server's console; it will be closed if it doesn't stop."]);
    }

    public async Task StopAsync()
    {
        if (StopSleeping())
        {
            Push();
            return;
        }
        Process? p;
        var patience = 90;
        lock (_gate)
        {
            _stopRequested = true;
            p = _proc is { HasExited: false } on ? on : null;
            if (p == null)
            {
                _startNumber++; // still being prepared, or about to restart after a crash: not any more
                State = ServerState.Stopped;
            }
            else
            {
                if (State == ServerState.Starting) patience = 180; // it only listens once the world is there
                State = ServerState.Stopping;
            }
        }
        if (p == null && !PcEnding) Quietly("Noting that the server is off", () => MarkOn(false));
        Push();
        if (p == null) return;
        using var over = new CancellationTokenSource();
        _ = AskToStopAsync(p, over.Token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(patience));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            AppendLog([$"[HostPilot] Server did not stop in {patience} s; killing it."]);
            try { p.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { AppendLog([$"[HostPilot] Killing it: {e.Message}"]); }
        }
        over.Cancel();
        // Java has exited, but the watcher may not have marked it Stopped yet; Restart's start would see
        // "Stopping" and quietly do nothing (found 2026-10-28: Restart left servers off).
        await _exited.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
    }

    /// <summary>Keeps asking until the server hears it: while it's still starting there's nothing to talk to yet. One that hangs never answers, so nobody waits for this.</summary>
    async Task AskToStopAsync(Process p, CancellationToken over)
    {
        while (!over.IsCancellationRequested && !p.HasExited)
        {
            try { await RequestStopAsync(p); return; }
            catch (Exception) { /* not reachable yet */ }
            await Task.Delay(1000, over).ContinueWith(_ => { });
        }
    }

    public async Task RestartAsync()
    {
        _restarting = true; // a shared world stays with this PC in between
        try { await StopAsync(); }
        finally { _restarting = false; }
        await StartAsync();
    }

    /// <summary>Finishes once the exit bookkeeping (state, log, Discord) is done, not just when Java exits.</summary>
    Task _exited = Task.CompletedTask;

    void Watch(Process p)
    {
        _onSince = null;
        Quietly("Reading when the server was started", () => _onSince = p.StartTime);
        var bookkept = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exited = bookkept.Task;
        _ = Task.Run(() => OnExitAsync(p, bookkept));
    }

    async Task OnExitAsync(Process p, TaskCompletionSource bookkept)
    {
        try { await ExitedAsync(p, bookkept); }
        catch (Exception e) { ServerManager.NoteProblem($"{Config.Name}, after it stopped: {e}"); }
        finally { bookkept.TrySetResult(); }
    }

    async Task ExitedAsync(Process p, TaskCompletionSource bookkept)
    {
        await p.WaitForExitAsync();
        int? code = null;
        try { code = p.ExitCode; } catch (InvalidOperationException) { }
        _rcon?.Dispose();
        _rcon = null;
        Quietly("Closing the live view", () => (Link as IDisposable)?.Dispose());
        Link = null;
        Quietly("Clearing the process note", () => File.Delete(PidFile));
        Players = [];
        var (restart, restarting, crashed) = (false, _restarting, false);
        lock (_gate)
        {
            if (_stopRequested || code == 0)
            {
                State = ServerState.Stopped;
            }
            else
            {
                State = ServerState.Crashed;
                Error = $"The server stopped unexpectedly (exit code {code?.ToString() ?? "?"}).";
                _crashes.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromMinutes(10));
                _crashes.Add(DateTime.UtcNow);
                restart = Config.AutoRestart && _crashes.Count <= 3 && !PcEnding && !Trying;
            }
            var pcWentDown = PcEnding || !_stopRequested && EndedByWindows(code);
            crashed = State == ServerState.Crashed && !pcWentDown;
            if (!restart && !pcWentDown) Quietly("Noting that the server is off", () => MarkOn(false));
            if (crashed && !Trying) Quietly("Telling about the crash", () => Notices.Crashed(this, restart));
        }
        Story.Stopped(crashed, WritesStory);
        if (WritesStory && !restart && !restarting && Config.StoryTeller != null) _ = Storyteller.AfterStopAsync(this);
        AppendLog([$"[HostPilot] {(State == ServerState.Crashed ? Error : "Server stopped.")}"]);
        if (BotPlayer.ServerId == Id) BotPlayer.Stop(); // it comes back when the server runs again and someone joins
        if (!Trying) _ = Upkeep.DiscordAsync(this, State == ServerState.Crashed ? $"💥 {Error}" : "🔴 The server stopped.");
        Push();
        Scripts.Fire("stop", r => [r.Wrap(State == ServerState.Crashed)]);
        bookkept.TrySetResult();
        if (!restart && !restarting && !Changing && Shared is { } shared) _ = shared.AfterStopAsync();
        if (restart)
        {
            AppendLog(["[HostPilot] Restarting in 5 s…"]);
            await Task.Delay(5000);
            if (State == ServerState.Crashed) await StartAsync();
        }
    }

    // ---------- sleeping ----------

    /// <summary>Called every 2 s: after N empty minutes, stop and let a SleepListener answer on the port.</summary>
    public async Task CheckIdleAsync()
    {
        if (Config.SleepAfterMinutes <= 0 || State != ServerState.Running || _rcon == null || Players.Count > 0 || Expected(this))
        {
            _emptySince = null;
            return;
        }
        _emptySince ??= DateTime.UtcNow;
        if (DateTime.UtcNow - _emptySince < TimeSpan.FromMinutes(Config.SleepAfterMinutes)) return;
        _emptySince = null;
        AppendLog([$"[HostPilot] Nobody online for {Config.SleepAfterMinutes} min: going to sleep to free memory. The first player to join wakes it."]);
        await StopAsync();
        UpdateConfig(c => c.Asleep = true);
        Sleep();
    }

    /// <summary>Start listening on the server's port (also used after an app restart).</summary>
    public void Sleep()
    {
        if (_sleeper != null || IsRunning) return;
        var port = Props().GetInt("server-port", 25565);
        try
        {
            _sleeper = new SleepListener(port, $"💤 {Config.Name} is asleep. Join to wake it up.", async () =>
            {
                AppendLog(["[HostPilot] Someone is joining: waking up."]);
                await StartAsync();
            });
            _sleeper.Start();
        }
        catch (System.Net.Sockets.SocketException e)
        {
            _sleeper = null;
            AppendLog([$"[HostPilot] Couldn't listen on port {port} while asleep: {e.Message}"]);
        }
        Push();
    }

    /// <summary>The server is being removed: nothing listens on its port or starts it any more.</summary>
    internal IDisposable Retire()
    {
        var hold = Exclusive("deleting it");
        lock (_gate) _startNumber++;
        Interlocked.Exchange(ref _sleeper, null)?.Dispose();
        _tail?.Dispose();
        return hold;
    }

    /// <summary>True if it was asleep.</summary>
    bool StopSleeping()
    {
        var s = Interlocked.Exchange(ref _sleeper, null);
        if (Config.Asleep) UpdateConfig(c => c.Asleep = false);
        if (s == null) return false;
        s.Dispose();
        return true;
    }

    // ---------- RCON ----------

    /// <summary>Give the server a random localhost-only RCON password it can't be reached without.</summary>
    void EnsureRcon(PropertiesFile props)
    {
        var changed = false;
        void Want(string key, string value)
        {
            if (props.Get(key) == value) return;
            props.Set(key, value);
            changed = true;
        }
        Want("enable-rcon", "true");
        Want("broadcast-rcon-to-ops", "false");
        if (string.IsNullOrEmpty(props.Get("rcon.password"))) Want("rcon.password", Files.RandomToken());
        var port = props.GetInt("rcon.port", 25575);
        if (!Net.PortFree(port)) Want("rcon.port", Net.FreePort(25576).ToString());
        if (changed) props.Save(PropsPath);
    }

    async Task LearnModSyncAsync()
    {
        try { await ModSync.LearnAsync(this); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { } // asked again when the panel or an invite needs it
    }

    async Task ConnectRconAsync(Process p)
    {
        while (!p.HasExited && _rcon == null)
        {
            try
            {
                var props = Props();
                var rcon = await RconClient.ConnectAsync("127.0.0.1", props.GetInt("rcon.port", 25575), props.Get("rcon.password") ?? "");
                if (p.HasExited || p != _proc) { rcon.Dispose(); return; }
                _rcon = rcon;
                if (_stopRequested) return; // it only came up to be stopped: nothing to announce or set up
                lock (_gate)
                    if (State == ServerState.Starting) State = ServerState.Running;
                Story.Started(WritesStory);
                Push();
                // "Ready" means commands work: RCON opens a moment after "Done", so scripts' first commands succeed.
                // Once per start, not on reconnects or old log lines.
                if (!_readyAnnounced)
                {
                    _readyAnnounced = true;
                    if (!Trying) _ = Upkeep.DiscordAsync(this, "🟢 The server is up.");
                    Scripts.Fire("ready", _ => []);
                    // An imported or reset world brings its own game rules; only touch them when the setting is on.
                    if (Config.AllowFastMovement) _ = ApplyMovementRulesAsync();
                    _ = LearnModSyncAsync();
                    Ranks.Forget(this);
                    Leaderboards.Forget(this);
                    _ = Community.TendAsync(this);
                }
                // No mod for this kind of server: the same live view, asked from its console. Before the player list, which it takes over.
                if (Link == null && !p.HasExited && !LinkSetup.Supported(Config) && ConsoleLink.Works(Config)) { Link = ConsoleLink.Start(this, _hub); Push(); }
                await RefreshPlayersAsync();
            }
            catch (Exception)
            {
                await Task.Delay(2000);
            }
        }
    }

    public async Task<string> SendAsync(string command)
    {
        if (!IsMinecraft)
        {
            if (Game.Talk == GameTalk.None) throw new InvalidOperationException($"HostPilot can't send commands to {Game.Name}. Use the game's own admin tools.");
            if (State is not (ServerState.Running or ServerState.Starting or ServerState.Stopping) || _proc is not { } p)
                throw new InvalidOperationException("The server isn't ready for commands yet.");
            return await GameConsole.SendAsync(Game.Talk, Config.ConsolePort, Config.ConsoleSecret, p.Id, command);
        }
        var rcon = _rcon ?? throw new InvalidOperationException("The server isn't ready for commands yet.");
        try
        {
            return await rcon.CommandAsync(command);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            rcon.Dispose();
            // Several commands can fail together: only the first one connects again.
            if (Interlocked.CompareExchange(ref _rcon, null, rcon) == rcon && _proc is { HasExited: false } p) _ = ConnectRconAsync(p);
            throw new InvalidOperationException("Lost the connection to the server; reconnecting.");
        }
    }

    /// <summary>Things the Link mod reports: joins and leaves update the list, deaths and leaves take snapshots.</summary>
    public void OnLinkEvent(System.Text.Json.Nodes.JsonObject e)
    {
        var kind = (string?)e["kind"];
        var uuid = (string?)e["uuid"] ?? "";
        var name = (string?)e["name"] ?? "";
        if (kind == "death" && e["inv"] is System.Text.Json.Nodes.JsonObject inv)
            Snapshots.Take(uuid, name, "death", inv["inv"]!.AsObject(), inv["ender"]!.AsObject(), (string?)e["text"]);
        else if (kind == "death" && Link is ConsoleLink seen && seen.Known(uuid, name) is { } dead && seen.AtDeath(name) is var (had, chest))
            Snapshots.Take(dead.Uuid, name, "death", had, chest, (string?)e["text"]);
        if (kind == "leave" && Link?.Known(uuid, name) is { } p)
            Snapshots.Take(p.Uuid, name, "leave", p.Inv, p.Ender, null);
        if (kind is "join" or "leave") _ = RefreshPlayersAsync();
        if (kind is "join" or "leave" or "death") NoteDown(e);
        var text = (string?)e["text"];
        switch (kind)
        {
            case "alias":
                Scripts.Alias(name, text ?? "");
                return; // a command, not chat: nobody else sees it
            case "whisper": // only the host sees these, on the Chat page
                var to = string.Join(", ", e["to"]?.AsArray().Select(x => (string?)x) ?? []);
                AddChat(new ChatLine(DateTime.UtcNow, "whisper", name, text ?? "", to));
                Scripts.FirePlayer("whisper", name, to, text);
                return;
            case "command":
                // Whispers already show in chat; everything else goes to the command log.
                if (text != null && !System.Text.RegularExpressions.Regex.IsMatch(text, @"^(msg|tell|w)\s", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    AddCommand(new ChatLine(DateTime.UtcNow, "command", name, text, null));
                return;
            case "join" or "leave":
                Scripts.FirePlayer(kind, name);
                break;
            case "chat":
                Scripts.FirePlayer("chat", name, text);
                break;
            case "death":
                var killer = (string?)e["killer"];
                Scripts.Fire("death", r => [r.Wrap(Scripts.Player(name)), r.Wrap(killer == null ? null : Scripts.Player(killer)), r.Wrap(text), r.Wrap((string?)e["mob"])]);
                break;
        }
        if (kind is "chat" or "join" or "leave" or "death") AddChat(new ChatLine(DateTime.UtcNow, kind, name, text ?? "", null));
        if (Config.DiscordJoins && !DiscordBot.Takes(this) /* it heard this as chat */ && kind is "join" or "leave" or "death")
            _ = Upkeep.DiscordAsync(this, kind switch
            {
                "join" => $"➡️ {name} joined.",
                "leave" => $"⬅️ {name} left.",
                _ => $"💀 {(string?)e["text"] ?? name + " died"}",
            });
    }

    /// <summary>For the server's story. The bot HostPilot plays isn't one of the friends.</summary>
    void NoteDown(System.Text.Json.Nodes.JsonObject e)
    {
        if (WritesStory && InStory((string?)e["name"]) && InStory((string?)e["killer"])) Story.Heard(e);
    }

    bool InStory(string? name) => name == null || !(BotPlayer.ServerId == Id && name == BotPlayer.Name()) && !Config.StoryLeftOut.Contains(name, StringComparer.OrdinalIgnoreCase);

    // ---------- chat ----------

    public sealed record ChatLine(DateTime Time, string Kind, string? Name, string Text, string? To);
    readonly LineLog ChatLog, CommandLog;

    public StoryNotes Story { get; }
    bool WritesStory => IsMinecraft && Config.StoryNotes && !Trying;

    /// <summary>The last 300 chat lines. Kept on disk too, so the Chat page survives app restarts and updates.</summary>
    public List<ChatLine> Chat() => ChatLog.All();

    void AddChat(ChatLine line)
    {
        ChatLog.Add(line);
        _hub.Broadcast(new { t = "chat", id = Id, line });
        DiscordBot.Heard(this, line);
    }

    /// <summary>A script speaking in chat as a named bot (server.sayAs): shown on the Chat page like a player.</summary>
    public void AddScriptChat(string name, string text) => AddChat(new ChatLine(DateTime.UtcNow, "bot", name, text, null));

    /// <summary>The last 300 commands players typed (owners' too: the host sees everything).</summary>
    public List<ChatLine> Commands() => CommandLog.All();

    void AddCommand(ChatLine line)
    {
        CommandLog.Add(line);
        _hub.Broadcast(new { t = "pcommand", id = Id, line });
    }

    /// <summary>"Allow fast movement" on: no speed checks for players and elytra (game rules; boats are the Link mod's part).</summary>
    public async Task ApplyMovementRulesAsync()
    {
        if (State != ServerState.Running) return; // game rules live in the world: applied when it's running
        var check = Config.AllowFastMovement ? "false" : "true";
        try
        {
            await SendAsync($"gamerule player_movement_check {check}");
            await SendAsync($"gamerule elytra_movement_check {check}");
        }
        catch (InvalidOperationException) { /* not ready yet: applied again when it is */ }
    }

    /// <summary>Chat from the panel as "[Host]": to everyone, or privately to one player.</summary>
    public async Task SendChatAsync(string text, string? to)
    {
        text = text.Trim();
        if (text.Length is 0 or > 256) throw new InvalidOperationException("Write a message of up to 256 characters.");
        if (to != null && !PlayerLines.IsName(to)) throw new InvalidOperationException("Unknown player.");
        // JSON-encoded, so a message with quotes or { } can't break the command.
        var json = System.Text.Json.JsonSerializer.Serialize(new object[]
        {
            "",
            new { text = to == null ? "[Host] " : "[Host → you] ", color = "#3fb950", bold = true },
            new { text, color = to == null ? "white" : "gray", italic = to != null },
        }, AsTyped);
        var reply = await SendAsync($"tellraw {to ?? "@a"} {json}");
        // To everyone with nobody online the reply is also "No player was found": that's fine, it's still in the history.
        if (to != null && reply.Contains("No player was found")) throw new InvalidOperationException($"{to} isn't online.");
        AddChat(new ChatLine(DateTime.UtcNow, "host", null, text, to));
    }

    /// <summary>Letters go as they are: \uXXXX is six bytes for each, and a long message in Cyrillic would no longer fit in one command.</summary>
    static readonly System.Text.Json.JsonSerializerOptions AsTyped = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Someone in the linked Discord channel, shown in the game's chat. JSON-encoded, like the host's own messages.</summary>
    public async Task SayFromDiscordAsync(string name, string text)
    {
        string Command() => "tellraw @a " + System.Text.Json.JsonSerializer.Serialize(new object[]
        {
            "", new { text = "[Discord] ", color = "#7289da" }, new { text = name + ": ", color = "gray" }, new { text, color = "white" },
        }, AsTyped);
        while (System.Text.Encoding.UTF8.GetByteCount(Command()) > RconClient.MaxRequestBytes && text.Length > 20) text = DiscordBot.Cut(text, text.Length * 3 / 4); // a row of emoji is long in bytes
        await SendAsync(Command());
        AddChat(new ChatLine(DateTime.UtcNow, "discord", name, text, null));
    }

    /// <summary>First join from a Tailscale account claims the name; later joins from other accounts are refused by the mod.</summary>
    public void LockNames(IEnumerable<LinkSession.Player> players)
    {
        // Over playit.gg every player arrives from 127.0.0.1 (playit's program on this PC), which looks like the host.
        if (!Config.LockNames || Config.Connection != Connections.Tailscale) return;
        var added = false;
        foreach (var p in players)
        {
            var (userId, _) = Tailscale.Who((string?)p.Info?["ip"]);
            var key = p.Name.ToLowerInvariant();
            if (userId == null || Config.NameLocks.ContainsKey(key)) continue;
            UpdateConfig(c => c.NameLocks = new(c.NameLocks) { [key] = userId });
            AppendLog([$"[HostPilot] Locked the name {p.Name} to {Tailscale.Who((string?)p.Info?["ip"]).user}'s Tailscale account."]);
            added = true;
        }
        if (added) _ = Link?.PushSettingsAsync();
    }

    /// <summary>Where players came from and which account they are, from the lines the server writes as they join.</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _from = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> _arriving = new();
    public string? JoinedFrom(string name) => _from.GetValueOrDefault(name);

    [System.Text.RegularExpressions.GeneratedRegex(@"^\[[^<]*?\]: UUID of player \S+ is ([0-9a-fA-F-]{36})$")]
    private static partial System.Text.RegularExpressions.Regex ArrivingRegex();

    /// <summary>On the server or just joining it, so their save file belongs to the server right now.</summary>
    public bool PlayerIsOn(string uuid) =>
        Link?.Players.ContainsKey(uuid.ToLowerInvariant()) == true
        || Guid.TryParse(uuid, out var id) && _arriving.TryGetValue(id, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(10) && IsRunning
        || PlayerDirectory.List(this).Any(k => k.Online && string.Equals(k.Uuid, uuid, StringComparison.OrdinalIgnoreCase));

    void Arrivals(string line)
    {
        if (ArrivingRegex().Match(line) is { Success: true } a && Guid.TryParse(a.Groups[1].Value, out var id)) _arriving[id] = DateTime.UtcNow;
        if (!line.Contains(" logged in with entity id ")) return;
        foreach (var (name, ip) in LagReport.Addresses([line]))
        {
            _from[name] = ip;
            if (!LinkSetup.Supported(Config)) _ = Task.Run(async () =>
            {
                try { await JoinGuard.CheckAsync(this, name, ip); }
                catch (Exception e) { AppendLog([$"[HostPilot] Couldn't check who {name} is: {e.Message}"]); }
            });
        }
    }

    public void SetPlayers(List<string> names)
    {
        if (names.SequenceEqual(Players)) return;
        Players = names;
        Push();
    }

    /// <summary>Player list via vanilla "list" (works for every server type; the Link mod reports it live instead).</summary>
    public async Task RefreshPlayersAsync()
    {
        if (Link is ConsoleLink live) { live.Nudge(); return; }
        if (_rcon == null || Link != null) return;
        try
        {
            // Plugins like EssentialsX put their own, differently worded /list in front of Minecraft's.
            var reply = await SendAsync(ServerTypes.AddonDir(Config) == "plugins" ? "minecraft:list" : "list");
            var colon = reply.IndexOf(':');
            SetPlayers(colon < 0 ? [] : reply[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList());
        }
        catch (InvalidOperationException) { }
    }

    // ---------- console ----------

    void StartTail(bool replayTail)
    {
        _tail?.Dispose();
        var path = IsMinecraft ? Path.Combine(Dir, "logs", "latest.log") : Path.Combine(Dir, Game.LogFile ?? "hostpilot-server.log");
        _tail = new LogTail(path, (lines, old) => AppendLog(lines, old), replayTail);
    }

    public void AppendLog(List<string> lines) => AppendLog(lines, false);

    /// <param name="history">Old lines shown for context (after an app restart): shown, but nothing reacts to them.</param>
    void AppendLog(List<string> lines, bool history)
    {
        if (Link is ConsoleLink asker && lines.Any(asker.Mine)) lines = lines.Where(l => !asker.Mine(l)).ToList();
        // Rust writes its whole command line to the log, with the password HostPilot gave its console.
        if (Config.ConsoleSecret is { Length: > 0 } secret && lines.Any(l => l.Contains(secret))) lines = lines.Select(l => l.Replace(secret, "***")).ToList();
        lock (_log)
        {
            foreach (var l in lines)
            {
                _log.AddLast(l);
                if (_log.Count > LogMax) _log.RemoveFirst();
            }
        }
        if (history)
        {
            _hub.Broadcast(new { t = "log", id = Id, lines });
            return;
        }
        foreach (var l in lines)
        {
            if (!IsMinecraft)
            {
                if (Game.ReadyText is { } ready && State == ServerState.Starting && l.Contains(ready)) MarkUp();
            }
            else
            {
                if (SaysStopping(l)) _stopRequested = true; // /stop typed in-game or in the console
                if (l.Contains("]: Done (") && State == ServerState.Starting)
                {
                    State = ServerState.Running;
                    Story.Started(WritesStory);
                    Push();
                }
            }
            if (!l.StartsWith("[HostPilot]") && !l.StartsWith("[Script ")) // scripts' own lines would loop back into them
            {
                var line = l;
                Scripts.Fire("output", r => [r.Wrap(line)]);
                if (IsMinecraft && PlayerLines.Advancement(l) is var (who, what, big))
                {
                    Scripts.FirePlayer("advancement", who, what);
                    if (WritesStory && InStory(who)) Story.Add(new(DateTime.UtcNow, StoryNotes.Advancement, who, what, Big: big));
                }
            }
            if (IsMinecraft && Asks.Read(l) != null) Push();
            if (IsMinecraft) Arrivals(l);
            // The mod tells joins, leaves and deaths once it has connected; until then the log does.
            if (WritesStory && Link == null && LinkSetup.Supported(Config) && PlayerLines.Read(l, Players) is { } seen && (string?)seen["kind"] is "join" or "leave" or "death") NoteDown(seen);
            if (IsMinecraft && !LinkSetup.Supported(Config) && PlayerLines.Read(l, Players) is { } e)
            {
                // No HostPilot Link on this kind of server: chat, joins and leaves come from its log instead.
                OnLinkEvent(e);
                // "!name" commands: the mod would hold them back from chat, here they show in it. With TLauncher players
                // allowed anyone can take an owner's name on these servers, and !restart is for owners, so not then.
                if ((string?)e["kind"] == "chat" && (string)e["text"]! is ['!', _, ..] said
                    && Scripts.Aliases().Contains(said[1..].Split(' ')[0].ToLowerInvariant()) && !Cracked)
                    _ = Task.Run(() => Scripts.Alias((string)e["name"]!, said));
                if ((string?)e["kind"] is "join" or "leave" or "death") _hub.Broadcast(new { t = "event", id = Id, ev = e }); // chat has its own tab
            }
            else if ((l.Contains(" joined the game") || l.Contains(" left the game")) && _rcon != null)
                _ = RefreshPlayersAsync();
        }
        _hub.Broadcast(new { t = "log", id = Id, lines });
    }

    /// <summary>The server's own word that someone typed /stop. Not a player saying the same in chat: that would hide a crash.</summary>
    internal static bool SaysStopping(string line)
    {
        var at = line.IndexOf("]: ", StringComparison.Ordinal);
        if (at < 0) return false;
        var said = line.AsSpan(at + 3).TrimEnd();
        if (said.SequenceEqual("Stopping the server")) return true;
        return said.StartsWith("[") && said.EndsWith(": Stopping the server]") && !said[1..^1].ContainsAny("[]<>"); // [Steve: Stopping the server]
    }

    public List<string> Log()
    {
        lock (_log) return [.. _log];
    }

    // ---------- stats ----------

    public void Sample()
    {
        var p = _proc;
        if (p == null || p.HasExited)
        {
            Cpu = 0;
            RamMb = 0;
            Performance.Flush();
            _worker?.Dispose();
            _worker = null;
            _lastSample = default; // the next run's process starts its CPU time from zero
            return;
        }
        try
        {
            if (Game.ArgLine != null || Game.CaptureOutput) p = Worker(p); // cmd.exe only waits for the game
            p.Refresh();
            var now = DateTime.UtcNow;
            var cpu = p.TotalProcessorTime;
            if (_lastSample != default)
                Cpu = Math.Max(0, (cpu - _lastCpu).TotalMilliseconds / (now - _lastSample).TotalMilliseconds / Environment.ProcessorCount * 100);
            _lastCpu = cpu;
            _lastSample = now;
            RamMb = p.WorkingSet64 >> 20;
            Performance.Add(PerfHistory.From(Cpu, RamMb, Players.Count, Link?.Perf as System.Text.Json.Nodes.JsonObject), DateTimeOffset.UtcNow);
            // The Overview graphs: kept here so they're full when the window (re)opens from the tray.
            lock (History)
            {
                History.Enqueue(new { Cpu = Math.Round(Cpu, 1), Ram = RamMb, Players = Players.Count, Tps = Link?.Perf == null ? null : Link?.Tps, Mspt = Link?.Perf == null ? null : Link?.Mspt });
                while (History.Count > 150) History.Dequeue(); // 5 minutes at one sample per 2 s
            }
        }
        catch (InvalidOperationException) { }
    }

    Process? _worker;
    DateTime _looked;

    /// <summary>The program that does the work for a server started through cmd.exe (found again when it changes, as launchers do).</summary>
    Process Worker(Process p)
    {
        if (_worker is { HasExited: false } known && DateTime.UtcNow - _looked < TimeSpan.FromSeconds(30)) return known;
        _looked = DateTime.UtcNow;
        var found = ProcessTree.Biggest(p.Id);
        if (found?.Id != _worker?.Id) _lastSample = default; // another process has its own clock
        _worker?.Dispose();
        return (_worker = found) ?? p;
    }

    public readonly Queue<object> History = new();

    public void Push() => _hub.Broadcast(new { t = "server", server = Summary() });
}

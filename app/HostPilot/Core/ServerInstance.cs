using System.Diagnostics;
using System.Globalization;

namespace HostPilot.Core;

public enum ServerState { Stopped, Starting, Running, Stopping, Crashed }

/// <summary>
/// One server folder and its (detached) java process. Commands go over RCON and the console is
/// read from latest.log, so the app can quit and re-attach without touching the server.
/// </summary>
public sealed class ServerInstance
{
    const int LogMax = 2000;

    public string Id { get; }
    public string Dir { get; }
    public ServerConfig Config { get; private set; }
    public ServerState State { get; private set; } = ServerState.Stopped;
    public string? Error { get; private set; }
    public List<string> Players { get; private set; } = [];
    public double Cpu { get; private set; }
    public LinkSession? Link { get; set; }
    public DateTime LastBackup { get; set; } = DateTime.Now; // first automatic one comes a full interval after start
    public Snapshots Snapshots { get; }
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
    bool _stopRequested;
    TimeSpan _lastCpu;
    DateTime _lastSample;

    public ServerInstance(string dir, Hub hub)
    {
        Dir = dir;
        Id = Path.GetFileName(dir);
        Config = ServerConfig.Load(dir);
        _hub = hub;
        Snapshots = new Snapshots(dir);
    }

    string PidFile => Path.Combine(Dir, ".hostpilot.pid");
    string PropsPath => Path.Combine(Dir, "server.properties");
    public PropertiesFile Props() => PropertiesFile.Load(PropsPath);
    public string WorldDir => Path.Combine(Dir, Props().Get("level-name") ?? "world");
    public bool IsRunning => _proc is { HasExited: false };

    public object Summary()
    {
        var p = Props();
        return new
        {
            Id, Config.Name, Config.McVersion, Config.Loader, Config.LoaderVersion, RamLimitMb = Config.RamMb,
            State = _sleeper != null ? "sleeping" : State.ToString().ToLowerInvariant(), Error,
            Config.SleepAfterMinutes,
            Port = p.GetInt("server-port", 25565),
            MaxPlayers = p.GetInt("max-players", 20),
            Cracked = p.Get("online-mode") == "false",
            Players, Cpu = Math.Round(Cpu, 1), RamMb,
            LinkSupported = LinkSetup.Supported(Config),
            Linked = Link != null,
            Link?.Perf,
            Config.Owners,
            Icon = File.Exists(Path.Combine(Dir, "server-icon.png")) ? File.GetLastWriteTimeUtc(Path.Combine(Dir, "server-icon.png")).Ticks : 0,
        };
    }

    public void UpdateConfig(Action<ServerConfig> change)
    {
        lock (_gate)
        {
            change(Config);
            Config.Save(Dir);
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
            if (p.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) != parts[1])
                throw new InvalidOperationException("pid reused");
            _proc = p;
            State = ServerState.Running;
            StartTail(fromEnd: true);
            Watch(p);
            _ = ConnectRconAsync(p);
        }
        catch (Exception)
        {
            File.Delete(PidFile);
        }
    }

    public async Task StartAsync()
    {
        StopSleeping();
        lock (_gate)
        {
            if (State is ServerState.Starting or ServerState.Running or ServerState.Stopping) return;
            State = ServerState.Starting;
            _stopRequested = false;
            Error = null;
        }
        Push();
        try
        {
            if (Files.IsLocked(Path.Combine(WorldDir, "session.lock")))
                throw new InvalidOperationException("The world is already open in another program (Auto-MCS?). Stop it there first.");
            var props = Props();
            var port = props.GetInt("server-port", 25565);
            if (!Net.PortFree(port))
                throw new InvalidOperationException($"Port {port} is already in use by another server. Change the port in Settings.");
            EnsureRcon(props);

            var major = await Versions.JavaMajorAsync(Config.McVersion);
            var java = Config.JavaPath ?? await Java.ResolveAsync(major, new Progress<string>(s => AppendLog([$"[HostPilot] {s}"])));
            var psi = new ProcessStartInfo(java) { WorkingDirectory = Dir, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in Java.Flags(Config.RamMb, major)) psi.ArgumentList.Add(a);
            foreach (var a in Config.ExtraJvmArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries)) psi.ArgumentList.Add(a);
            foreach (var a in Config.LaunchArgs) psi.ArgumentList.Add(a);

            // Xms is committed the moment Java starts; running out of commit crashes OTHER running servers too.
            var (_, _, freeCommit) = SystemInfo.Memory();
            var need = Config.RamMb / 2 + 400;
            if (freeCommit < need)
                throw new InvalidOperationException(
                    $"Windows can only spare {freeCommit / 1024.0:0.0} GB of memory and this server needs about {need / 1024.0:0.0} GB to start. " +
                    "Close something, or lower this server's RAM in Settings.");

            var setupLog = new Progress<string>(m => AppendLog([$"[HostPilot] {m}"]));
            await LinkSetup.PrepareAsync(this, setupLog);
            await Skins.PrepareAsync(this, setupLog);
            AppendLog([$"[HostPilot] Starting with Java {major}, {Config.RamMb / 1024.0:0.#} GB RAM…"]);
            StartTail(fromEnd: true); // the old latest.log is replaced on start; LogTail notices and rewinds
            var proc = Process.Start(psi) ?? throw new InvalidOperationException("Java did not start.");
            // The host plays on this PC too: a step above normal keeps ticks on time when the game, Discord
            // or a browser want the CPU, without the starvation risk of High.
            try { proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _proc = proc;
            File.WriteAllText(PidFile, $"{proc.Id} {proc.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)}");
            Watch(proc);
            _ = ConnectRconAsync(proc);
        }
        catch (Exception e)
        {
            lock (_gate)
            {
                State = ServerState.Stopped;
                Error = e.Message;
            }
            AppendLog([$"[HostPilot] Could not start: {e.Message}"]);
            Push();
        }
    }

    public async Task StopAsync()
    {
        if (StopSleeping())
        {
            Push();
            return;
        }
        var p = _proc;
        if (p == null || p.HasExited)
        {
            State = ServerState.Stopped;
            Push();
            return;
        }
        _stopRequested = true;
        State = ServerState.Stopping;
        Push();
        try { await SendAsync("stop"); }
        catch (Exception) { /* not reachable yet: fall through to the kill timer */ }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            AppendLog(["[HostPilot] Server did not stop in 90 s; killing it."]);
            p.Kill(entireProcessTree: true);
        }
        // Java has exited, but the watcher may not have marked it Stopped yet; Restart's start would see
        // "Stopping" and quietly do nothing (found 2026-10-28: Restart left servers off).
        await _exited.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    /// <summary>Finishes once the exit bookkeeping (state, log, Discord) is done, not just when Java exits.</summary>
    Task _exited = Task.CompletedTask;

    void Watch(Process p)
    {
        var bookkept = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exited = bookkept.Task;
        _ = Task.Run(() => OnExitAsync(p, bookkept));
    }

    async Task OnExitAsync(Process p, TaskCompletionSource bookkept)
    {
        await p.WaitForExitAsync();
        int? code = null;
        try { code = p.ExitCode; } catch (InvalidOperationException) { }
        _rcon?.Dispose();
        _rcon = null;
        Link = null;
        if (File.Exists(PidFile)) File.Delete(PidFile);
        Players = [];
        var restart = false;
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
                restart = Config.AutoRestart && _crashes.Count <= 3;
            }
        }
        AppendLog([$"[HostPilot] {(State == ServerState.Crashed ? Error : "Server stopped.")}"]);
        _ = Upkeep.DiscordAsync(this, State == ServerState.Crashed ? $"💥 {Error}" : "🔴 The server stopped.");
        Push();
        bookkept.TrySetResult();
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
        if (Config.SleepAfterMinutes <= 0 || State != ServerState.Running || _rcon == null || Players.Count > 0)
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

    async Task ConnectRconAsync(Process p)
    {
        while (!p.HasExited && _rcon == null)
        {
            try
            {
                var props = Props();
                _rcon = await RconClient.ConnectAsync("127.0.0.1", props.GetInt("rcon.port", 25575), props.Get("rcon.password") ?? "");
                lock (_gate)
                    if (State == ServerState.Starting) State = ServerState.Running;
                Push();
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
        var rcon = _rcon ?? throw new InvalidOperationException("The server isn't ready for commands yet.");
        try
        {
            return await rcon.CommandAsync(command);
        }
        catch (IOException)
        {
            rcon.Dispose();
            _rcon = null;
            if (_proc is { HasExited: false } p) _ = ConnectRconAsync(p);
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
        if (kind == "leave" && Link?.Players.TryGetValue(uuid, out var p) == true)
            Snapshots.Take(uuid, name, "leave", p.Inv, p.Ender, null);
        if (kind is "join" or "leave") _ = RefreshPlayersAsync();
        if (Config.DiscordJoins && kind is "join" or "leave" or "death")
            _ = Upkeep.DiscordAsync(this, kind switch
            {
                "join" => $"➡️ {name} joined.",
                "leave" => $"⬅️ {name} left.",
                _ => $"💀 {(string?)e["text"] ?? name + " died"}",
            });
    }

    /// <summary>First join from a Tailscale account claims the name; later joins from other accounts are refused by the mod.</summary>
    public void LockNames(IEnumerable<LinkSession.Player> players)
    {
        if (!Config.LockNames) return;
        var added = false;
        foreach (var p in players)
        {
            var (userId, _) = Tailscale.Who((string?)p.Info?["ip"]);
            var key = p.Name.ToLowerInvariant();
            if (userId == null || Config.NameLocks.ContainsKey(key)) continue;
            UpdateConfig(c => c.NameLocks[key] = userId);
            AppendLog([$"[HostPilot] Locked the name {p.Name} to {Tailscale.Who((string?)p.Info?["ip"]).user}'s Tailscale account."]);
            added = true;
        }
        if (added) _ = Link?.PushSettingsAsync();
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
        if (_rcon == null || Link != null) return;
        try
        {
            var reply = await SendAsync("list");
            var colon = reply.IndexOf(':');
            SetPlayers(colon < 0 ? [] : reply[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList());
        }
        catch (InvalidOperationException) { }
    }

    // ---------- console ----------

    void StartTail(bool fromEnd)
    {
        _tail?.Dispose();
        _tail = new LogTail(Path.Combine(Dir, "logs", "latest.log"), AppendLog, fromEnd);
    }

    public void AppendLog(List<string> lines)
    {
        lock (_log)
        {
            foreach (var l in lines)
            {
                _log.AddLast(l);
                if (_log.Count > LogMax) _log.RemoveFirst();
            }
        }
        foreach (var l in lines)
        {
            if (l.Contains("Stopping the server")) _stopRequested = true; // /stop typed in-game or in the console
            if (l.Contains("]: Done (") && State == ServerState.Starting)
            {
                State = ServerState.Running;
                Push();
                _ = Upkeep.DiscordAsync(this, "🟢 The server is up.");
            }
            if ((l.Contains(" joined the game") || l.Contains(" left the game")) && _rcon != null)
                _ = RefreshPlayersAsync();
        }
        _hub.Broadcast(new { t = "log", id = Id, lines });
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
            return;
        }
        try
        {
            p.Refresh();
            var now = DateTime.UtcNow;
            var cpu = p.TotalProcessorTime;
            if (_lastSample != default)
                Cpu = (cpu - _lastCpu).TotalMilliseconds / (now - _lastSample).TotalMilliseconds / Environment.ProcessorCount * 100;
            _lastCpu = cpu;
            _lastSample = now;
            RamMb = p.WorkingSet64 >> 20;
            // The Overview graphs: kept here so they're full when the window (re)opens from the tray.
            lock (History)
            {
                History.Enqueue(new { Cpu = Math.Round(Cpu, 1), Ram = RamMb, Players = Players.Count, Link?.Tps, Mspt = Link?.Mspt });
                while (History.Count > 150) History.Dequeue(); // 5 minutes at one sample per 2 s
            }
        }
        catch (InvalidOperationException) { }
    }

    public readonly Queue<object> History = new();

    public void Push() => _hub.Broadcast(new { t = "server", server = Summary() });
}

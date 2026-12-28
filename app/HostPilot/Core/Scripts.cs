using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Runtime.Interop;

namespace HostPilot.Core;

/// <summary>
/// HostPilot scripts: Auto-MCS's amscript idea in JavaScript. Each server has a hostpilot-scripts folder of .js files;
/// scripts react to events (join, leave, chat, death, advancement, output, start, ready, stop), add "!name" chat
/// commands, and run timers. They run in Jint, a sandboxed engine: no files, no network, no .NET, and every call is
/// capped in time, memory and recursion, so a broken script can't hurt the server or HostPilot.
/// </summary>
public sealed partial class ScriptHost : IDisposable
{
    public static readonly string[] Events = ["start", "ready", "stop", "join", "leave", "chat", "whisper", "death", "advancement", "output"];
    static readonly Regex ValidFile = new(@"^[A-Za-z0-9 _-]{1,40}\.js$");

    readonly ServerInstance _s;
    readonly Dictionary<string, ScriptRuntime> _scripts = new(StringComparer.OrdinalIgnoreCase);
    readonly object _gate = new();
    JsonObject? _store;
    Timer? _saveStore;

    public ScriptHost(ServerInstance s) => _s = s;

    public string Dir => Path.Combine(_s.Dir, "hostpilot-scripts");
    internal ServerInstance Server => _s;

    public static string CheckName(string file) =>
        ValidFile.IsMatch(file) ? file : throw new InvalidOperationException("Script names can use letters, numbers, spaces, - and _, and end in .js.");

    /// <summary>(Re)loads every enabled script. Safe to call any time; old timers and handlers go away first.</summary>
    public void LoadAll()
    {
        lock (_gate)
        {
            foreach (var r in _scripts.Values) r.Dispose();
            _scripts.Clear();
            if (!Directory.Exists(Dir)) return;
            foreach (var file in Directory.GetFiles(Dir, "*.js").Select(Path.GetFileName).Order())
                if (!_s.Config.DisabledScripts.Contains(file!, StringComparer.OrdinalIgnoreCase))
                    _scripts[file!] = new ScriptRuntime(this, file!, File.ReadAllText(Path.Combine(Dir, file!)));
        }
        AliasesChanged();
    }

    public void Reload(string file)
    {
        lock (_gate)
        {
            if (_scripts.Remove(file, out var old)) old.Dispose();
            var path = Path.Combine(Dir, file);
            if (File.Exists(path) && !_s.Config.DisabledScripts.Contains(file, StringComparer.OrdinalIgnoreCase))
                _scripts[file] = new ScriptRuntime(this, file, File.ReadAllText(path));
        }
        AliasesChanged();
    }

    public object Describe(string file)
    {
        ScriptRuntime? r;
        lock (_gate) _scripts.TryGetValue(file, out r);
        return new
        {
            file,
            enabled = !_s.Config.DisabledScripts.Contains(file, StringComparer.OrdinalIgnoreCase),
            running = r != null,
            events = r?.Handlers.Keys.Order().ToArray() ?? [],
            commands = r?.Commands.Keys.Order().Select(c => "!" + c).ToArray() ?? [],
            timers = r?.TimerCount ?? 0,
            errors = r?.ErrorList() ?? [],
        };
    }

    public List<object> List() =>
        Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.js").Select(Path.GetFileName).Order().Select(f => Describe(f!)).ToList() : [];

    /// <summary>Whether any script runs here: they read where players are, so the server is asked more often then.</summary>
    public bool Any { get { lock (_gate) return _scripts.Count > 0; } }

    // ---------- events ----------

    public void Fire(string ev, Func<ScriptRuntime, JsValue[]> args)
    {
        List<ScriptRuntime> all;
        lock (_gate) all = [.. _scripts.Values];
        foreach (var r in all) r.Fire(ev, args);
    }

    public void FirePlayer(string ev, string name, params object?[] more) =>
        Fire(ev, r => [r.Wrap(Player(name)), .. more.Select(r.Wrap)]);

    /// <summary>"!name args" from chat (the Link mod held it back from chat). Built-ins first, then scripts.</summary>
    public void Alias(string name, string text)
    {
        var parts = text.TrimStart('!').Split(' ', 2, StringSplitOptions.TrimEntries);
        var cmd = parts[0].ToLowerInvariant();
        var args = parts.Length > 1 ? parts[1] : "";
        var player = Player(name);
        if (BuiltIn(cmd, player, args)) return;
        List<ScriptRuntime> all;
        lock (_gate) all = [.. _scripts.Values];
        var handled = false;
        foreach (var r in all) handled |= r.RunCommand(cmd, player, args);
        if (!handled) player.Tell($"Unknown command !{cmd}. Try !help.", "red");
    }

    /// <summary>
    /// The host's own "!name", from the panel or another script: runs it as an owner who isn't in the game. What the script
    /// would have told that player comes back instead. Null when no script here has that command.
    /// </summary>
    internal async Task<(string text, bool bad)?> AsHostAsync(string cmd, string args = "")
    {
        List<ScriptRuntime> all;
        lock (_gate) all = [.. _scripts.Values.Where(r => r.Commands.ContainsKey(cmd))];
        if (all.Count == 0) return null;
        var heard = ("", false);
        var host = new ScriptPlayer(this, "HostPilot", null, null, true, (text, color) => heard = (text, color == "red"));
        foreach (var r in all) await r.CommandAsync(cmd, host, args);
        return heard;
    }

    /// <summary>The "!names" of this server's own scripts.</summary>
    internal string[] ScriptCommands() { lock (_gate) return [.. _scripts.Values.SelectMany(r => r.Commands.Keys).Distinct().Order()]; }

    /// <summary>Every "!name" HostPilot answers; the mod keeps these out of chat.</summary>
    public string[] Aliases()
    {
        lock (_gate)
            return [.. BuiltIns.Keys, .. _scripts.Values.SelectMany(r => r.Commands.Keys)];
    }

    void AliasesChanged() => _ = _s.Link?.PushSettingsAsync(force: true);

    // ---------- built-in owner commands (Auto-MCS's !restart, !backup, …) ----------

    static readonly Dictionary<string, (bool owner, string help)> BuiltIns = new()
    {
        ["help"] = (false, "list the commands you can use"),
        ["tps"] = (false, "how smoothly the server runs"),
        ["online"] = (false, "who is online"),
        ["backup"] = (true, "save a backup now"),
        ["restart"] = (true, "restart the server (warns everyone)"),
    };

    bool BuiltIn(string cmd, ScriptPlayer p, string args)
    {
        if (!BuiltIns.TryGetValue(cmd, out var b)) return false;
        if (b.owner && !p.IsOwner) { p.Tell("Only the server's owners can use that.", "red"); return true; }
        switch (cmd)
        {
            case "help":
                List<(string name, string help)> list = [.. BuiltIns.Where(x => !x.Value.owner || p.IsOwner).Select(x => (x.Key, x.Value.help))];
                lock (_gate) list.AddRange(_scripts.Values.SelectMany(r => r.Commands.Select(c => (c.Key, c.Value.help))));
                foreach (var (name, help) in list.OrderBy(x => x.name)) p.Tell($"!{name}{(help.Length > 0 ? $" - {help}" : "")}", "gray");
                break;
            case "tps":
                var perf = _s.Link?.Perf;
                p.Tell(perf == null ? "Not measured yet." : $"{(double?)perf["tps"]} of {(double?)perf["target"] ?? 20} ticks a second, {(double?)perf["mspt"]} ms per tick.", "aqua");
                break;
            case "online":
                p.Tell($"Online ({_s.Players.Count}): {string.Join(", ", _s.Players)}", "aqua");
                break;
            case "backup":
                p.Tell("Backing up…", "gray");
                _ = Task.Run(async () =>
                {
                    try { await Backups.CreateAsync(_s, "manual"); p.Tell("Backup saved.", "green"); }
                    catch (Exception e) { p.Tell($"Backup failed: {e.Message}", "red"); }
                });
                break;
            case "restart":
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Say($"Restarting in 10 seconds ({p.Name} asked)…", "yellow");
                        await Task.Delay(10_000);
                        await _s.RestartAsync();
                    }
                    catch (Exception e) { _s.AppendLog([$"[HostPilot] The restart {p.Name} asked for didn't work: {e.Message}"]); }
                });
                break;
        }
        return true;
    }

    // ---------- the API scripts use ----------

    internal ScriptPlayer Player(string name)
    {
        var link = _s.Link?.Players.Values.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return new ScriptPlayer(this, link?.Name ?? name, link?.Uuid, link?.Info,
            _s.Config.Owners.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Tests put their own server here: who is online, and what it answers.</summary>
    internal (string[] players, Func<string, string> answer)? Stand;
    internal IReadOnlyList<string> Online => Stand?.players ?? (IReadOnlyList<string>)_s.Players;
    internal bool Up => Stand != null || _s.State == ServerState.Running;

    internal string Run(string command)
    {
        if (Stand is { } stand) return stand.answer(command.TrimStart('/'));
        if (_s.State != ServerState.Running) throw new InvalidOperationException("The server isn't running.");
        var t = _s.SendAsync(command.TrimStart('/'));
        return t.Wait(TimeSpan.FromSeconds(8)) ? t.Result : throw new InvalidOperationException($"No answer to \"{command}\".");
    }

    /// <summary>tellraw with the text JSON-encoded, so quotes or { } in a message can't break or inject commands.</summary>
    internal static string Tellraw(string target, string text, string? color) =>
        $"tellraw {target} {JsonSerializer.Serialize(new { text, color = color ?? "white" })}";

    internal Task Say(string text, string? color = null) => _s.SendAsync(Tellraw("@a", text, color));

    internal void Log(string script, string text) => _s.AppendLog([$"[Script {script}] {text}"]);

    /// <summary>Reads or changes the stored values. All of a server's scripts share them and run side by side, so one at a time.</summary>
    internal T Stored<T>(Func<JsonObject, T> use)
    {
        lock (_storeGate) return use(Store());
    }

    readonly object _storeGate = new();

    internal JsonObject Store()
    {
        lock (_storeGate)
        {
            if (_store != null) return _store;
            var file = Path.Combine(Dir, "store.json");
            try { _store = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null; }
            catch (JsonException) { /* broken file: start over rather than stop every script */ }
            return _store ??= [];
        }
    }

    internal void StoreChanged()
    {
        // Saved a second after the last change: scripts may set many values in a row.
        lock (_storeGate)
        {
            if (_gone) return;
            _unsaved = true;
            _saveStore ??= new Timer(_ => SaveStore());
            _saveStore.Change(1000, Timeout.Infinite);
        }
    }

    bool _unsaved, _gone;

    void SaveStore()
    {
        lock (_storeGate)
        {
            if (!_unsaved) return;
            // A full disk mustn't end HostPilot: on a timer nobody else would catch it. The next change tries again.
            try { Files.WriteAtomic(Path.Combine(Dir, "store.json"), _store?.ToJsonString(Json.Opts) ?? "{}"); _unsaved = false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _s.AppendLog([$"[HostPilot] What the scripts remember couldn't be saved: {e.Message}"]); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var r in _scripts.Values) r.Dispose();
            _scripts.Clear();
        }
        lock (_storeGate)
        {
            if (Directory.Exists(Dir)) SaveStore(); // not when the server was just deleted
            _gone = true;
            _saveStore?.Dispose();
        }
    }
}

/// <summary>One loaded script: its engine, handlers, commands and timers. Calls into one engine never overlap.</summary>
public sealed class ScriptRuntime : IDisposable
{
    readonly ScriptHost _host;
    readonly Engine _engine;
    readonly SemaphoreSlim _lock = new(1, 1);
    readonly List<Timer> _timers = []; // also its own lock
    volatile bool _disposed;

    public string Name { get; }
    // A script can add to these while an event is being handed out on another thread.
    public ConcurrentDictionary<string, ImmutableList<JsValue>> Handlers { get; } = [];
    public ConcurrentDictionary<string, (JsValue fn, string help, bool owner)> Commands { get; } = [];
    public Queue<string> Errors { get; } = new();
    public string[] ErrorList() { lock (Errors) return [.. Errors]; }
    public int TimerCount { get { lock (_timers) return _timers.Count; } }

    public ScriptRuntime(ScriptHost host, string name, string code)
    {
        _host = host;
        Name = name;
        _engine = new Engine(o => o
            .TimeoutInterval(TimeSpan.FromSeconds(10))
            .LimitMemory(64_000_000)
            .LimitRecursion(256)
            .MaxStatements(10_000_000)
            .SetTypeResolver(new TypeResolver { MemberNameComparer = StringComparer.OrdinalIgnoreCase }));
        _engine.SetValue("on", new Action<string, JsValue>(On));
        _engine.SetValue("command", new Action<string, JsValue, JsValue>(Command));
        _engine.SetValue("every", new Action<double, string, JsValue>(Every));
        _engine.SetValue("after", new Action<double, JsValue>(After));
        _engine.SetValue("server", new ScriptServer(host, this));
        _engine.SetValue("store", new ScriptStore(host, _engine));
        _engine.SetValue("ai", new ScriptAi(this));
        Guard(() => _engine.Execute(code, name));
    }

    void On(string ev, JsValue fn)
    {
        if (ev == null) throw new ArgumentException("on(event, handler): name the event, e.g. on('join', …).");
        if (!ScriptHost.Events.Contains(ev)) throw new ArgumentException($"Unknown event \"{ev}\". Use one of: {string.Join(", ", ScriptHost.Events)}.");
        if (fn is not Jint.Native.Function.Function) throw new ArgumentException("on(event, handler): the handler must be a function.");
        Handlers.AddOrUpdate(ev, [fn], (_, list) => list.Add(fn));
    }

    void Command(string name, JsValue fn, JsValue options)
    {
        name = (name ?? "").TrimStart('!').ToLowerInvariant();
        if (!Regex.IsMatch(name, "^[a-z0-9_-]{1,24}$")) throw new ArgumentException("Command names are 1-24 letters, numbers, - or _.");
        if (fn is not Jint.Native.Function.Function) throw new ArgumentException("command(name, handler): the handler must be a function.");
        // A left-out argument arrives as null, not undefined.
        var opts = options is { } o && o.IsObject() ? o.AsObject() : null;
        var help = opts?.Get("help") is { } h && h.IsString() ? h.AsString() : "";
        var owner = opts?.Get("ownerOnly") is { } ow && ow.IsBoolean() && ow.AsBoolean();
        Commands[name] = (fn, help, owner);
    }

    void Every(double amount, string unit, JsValue fn)
    {
        if (fn is not Jint.Native.Function.Function) throw new ArgumentException("every(amount, unit, fn): the last part must be a function.");
        var seconds = amount * (unit ?? "").TrimEnd('s') switch
        {
            "tick" => 0.05, "second" => 1, "minute" => 60, "hour" => 3600,
            _ => throw new ArgumentException("every(amount, unit, fn): unit is 'seconds', 'minutes', 'hours' or 'ticks'."),
        };
        if (seconds < 1) throw new ArgumentException("every(): one second is the fastest a timer can run.");
        var period = TimeSpan.FromSeconds(seconds);
        var waiting = 0;
        Keep(new Timer(_ =>
        {
            // One that takes longer than its own period skips a turn: they'd pile up otherwise.
            if (_host.Up && Interlocked.Exchange(ref waiting, 1) == 0)
                Call(() => { Volatile.Write(ref waiting, 0); _engine.Invoke(fn); });
        }, null, period, period));
    }

    void Keep(Timer t)
    {
        lock (_timers)
            if (_disposed) t.Dispose();
            else _timers.Add(t);
    }

    void After(double seconds, JsValue fn)
    {
        if (fn is not Jint.Native.Function.Function) throw new ArgumentException("after(seconds, fn): the last part must be a function.");
        Timer t = null!;
        t = new Timer(_ =>
        {
            Call(() => _engine.Invoke(fn));
            lock (_timers) _timers.Remove(t);
            t.Dispose();
        });
        Keep(t);
        t.Change(TimeSpan.FromSeconds(Math.Max(0, seconds)), Timeout.InfiniteTimeSpan);
    }

    public void Fire(string ev, Func<ScriptRuntime, JsValue[]> args)
    {
        if (!Handlers.TryGetValue(ev, out var list)) return;
        foreach (var fn in list) Call(() => _engine.Invoke(fn, args(this)));
    }

    public bool RunCommand(string cmd, ScriptPlayer player, string args)
    {
        if (!Commands.ContainsKey(cmd)) return false;
        _ = CommandAsync(cmd, player, args);
        return true;
    }

    /// <summary>Done when the script is.</summary>
    internal Task CommandAsync(string cmd, ScriptPlayer player, string args)
    {
        if (!Commands.TryGetValue(cmd, out var c)) return Task.CompletedTask;
        if (c.owner && !player.IsOwner) { player.Tell("Only the server's owners can use that.", "red"); return Task.CompletedTask; }
        var argList = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Call(() => _engine.Invoke(c.fn, Wrap(player), JsValue.FromObject(_engine, argList)));
    }

    public JsValue Wrap(object? value) => value == null ? JsValue.Null : JsValue.FromObject(_engine, value);

    /// <summary>Calls a script function later (like an AI answer arriving), in turn with everything else.</summary>
    internal void Later(JsValue fn, params object?[] args) => Call(() => _engine.Invoke(fn, args.Select(Wrap).ToArray()));

    internal Engine Engine => _engine;

    /// <summary>Runs on the thread pool, one call at a time per script; errors land in the console and the Scripts page.</summary>
    Task Call(Action body) => Task.Run(async () =>
    {
        await _lock.WaitAsync();
        try
        {
            if (!_disposed) Guard(body);
        }
        finally { _lock.Release(); }
    });

    void Guard(Action body)
    {
        try { body(); }
        catch (Exception e)
        {
            var msg = e switch
            {
                Jint.Runtime.JavaScriptException js => $"{js.Error} (line {js.Location.Start.Line})",
                TimeoutException => "took longer than 10 seconds and was stopped",
                Jint.Runtime.MemoryLimitExceededException => "used too much memory and was stopped",
                Jint.Runtime.StatementsCountOverflowException => "ran too many steps (endless loop?) and was stopped",
                Jint.Runtime.RecursionDepthOverflowException => "called itself too deep and was stopped",
                Acornima.ParseErrorException p => $"syntax error: {p.Description} (line {p.LineNumber})",
                _ => e.InnerException?.Message ?? e.Message,
            };
            lock (Errors)
            {
                Errors.Enqueue($"{DateTime.Now:HH:mm:ss} {msg}");
                while (Errors.Count > 5) Errors.Dequeue();
            }
            _host.Log(Name, $"Error: {msg}");
        }
    }

    public void Dispose()
    {
        lock (_timers)
        {
            _disposed = true;
            foreach (var t in _timers) t.Dispose();
            _timers.Clear();
        }
    }
}

/// <summary>"server" in scripts.</summary>
public sealed class ScriptServer(ScriptHost host, ScriptRuntime script)
{
    public string Name => host.Server.Config.Name;
    public string Version => host.Server.Config.McVersion;
    public bool Online => host.Server.State == ServerState.Running;
    public double? Tps => (double?)host.Server.Link?.Perf?["tps"];
    public ScriptPlayer[] Players => host.Online.Select(host.Player).ToArray();
    public ScriptPlayer? Player(string name) => host.Online.Contains(name, StringComparer.OrdinalIgnoreCase) ? host.Player(name) : null;
    public string Run(string command) => host.Run(command);
    /// <summary>The "!names" of all scripts that are on, and a way to use one of them as the host.</summary>
    public string[] Commands => host.ScriptCommands();
    public void Command(string name, string? args = null) => _ = host.AsHostAsync((name ?? "").TrimStart('!').ToLowerInvariant(), args ?? "");
    public void Say(string text, string? color = null) => host.Run(ScriptHost.Tellraw("@a", text, color));

    /// <summary>"[name] text" to everyone, e.g. a chat bot; it also shows in the host's Chat page.</summary>
    public void SayAs(string name, string text, string? color = null)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Bot" : name.Trim()[..Math.Min(name.Trim().Length, 24)];
        var json = JsonSerializer.Serialize(new object[]
        {
            "", new { text = $"[{name}] ", color = color ?? "aqua", bold = true }, new { text, color = "white" },
        });
        host.Run($"tellraw @a {json}");
        host.Server.AddScriptChat(name, text);
    }

    public void Log(object? text) => host.Log(script.Name, text?.ToString() ?? "");
    public void Backup() => _ = Task.Run(async () =>
    {
        try { await Backups.CreateAsync(host.Server, "script"); }
        catch (Exception e) { host.Log(script.Name, $"Backup failed: {e.Message}"); }
    });
    public void Restart() => _ = Task.Run(async () =>
    {
        try { await host.Server.RestartAsync(); }
        catch (Exception e) { host.Log(script.Name, $"The restart didn't work: {e.Message}"); }
    });
}

/// <summary>"player" in scripts: what the Link mod knows about them, plus ways to talk to and move them.</summary>
public sealed class ScriptPlayer(ScriptHost host, string name, string? uuid, JsonObject? info, bool owner, Action<string, string?>? hear = null)
{
    public string Name => name;
    public string? Uuid => uuid;
    public bool IsOwner => owner;
    public bool Online => info != null;
    public double? X => (double?)info?["x"];
    public double? Y => (double?)info?["y"];
    public double? Z => (double?)info?["z"];
    public string? Dimension => (string?)info?["dim"];
    public double? Health => (double?)info?["health"];
    public int? Food => (int?)info?["food"];
    public int? Level => (int?)info?["xpLevel"];
    public string? Gamemode => (string?)info?["gamemode"];
    public int? Ping => (int?)info?["ping"];

    public void Tell(string text, string? color = null)
    {
        if (hear != null) { hear(text, color); return; } // the host, at the panel
        try { host.Run(ScriptHost.Tellraw(name, text, color)); } catch (InvalidOperationException) { /* server stopping */ }
    }
    public void Title(string text, string? subtitle = null)
    {
        if (subtitle != null) host.Run($"title {name} subtitle {JsonSerializer.Serialize(new { text = subtitle })}");
        host.Run($"title {name} title {JsonSerializer.Serialize(new { text })}");
    }
    public string Run(string command) => host.Run($"execute as {name} at {name} run {command.TrimStart('/')}");
    public string Give(string item, int count = 1) => host.Run($"give {name} {item} {Math.Clamp(count, 1, 6400)}");
    public string Teleport(double x, double y, double z) => host.Run(FormattableString.Invariant($"tp {name} {x} {y} {z}"));
    public string TeleportTo(string other) => host.Run($"tp {name} {other}");
    public string Kick(string reason = "Kicked by a script") => host.Run($"kick {name} {reason}");
    public override string ToString() => name;
}

/// <summary>"store" in scripts: values that survive restarts (hostpilot-scripts/store.json), shared by this server's scripts.</summary>
public sealed class ScriptStore(ScriptHost host, Engine engine)
{
    public JsValue Get(string key, JsValue? fallback = null)
    {
        var text = host.Stored(all => all[key]?.ToJsonString());
        return text == null ? fallback ?? JsValue.Undefined : new Jint.Native.Json.JsonParser(engine).Parse(text);
    }

    public void Set(string key, JsValue value)
    {
        var json = new Jint.Native.Json.JsonSerializer(engine).Serialize(value).ToString();
        var node = json == "undefined" ? null : JsonNode.Parse(json);
        host.Stored(all => all[key] = node);
        host.StoreChanged();
    }

    public void Delete(string key)
    {
        host.Stored(all => all.Remove(key));
        host.StoreChanged();
    }
}

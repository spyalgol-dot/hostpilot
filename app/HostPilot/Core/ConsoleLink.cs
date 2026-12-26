using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// The same live view of a server that the HostPilot Link mod gives, for servers that mod doesn't run on: Paper, Purpur,
/// NeoForge, Forge, Vanilla and older Fabric. It asks the server's own console (RCON, reachable from this PC only) where
/// everyone is and what they carry, and changes items with the game's own commands. Nothing has to be installed.
/// It uses a connection of its own, so a long answer never holds up the console, and asks less when nobody is watching.
/// </summary>
public sealed partial class ConsoleLink : LinkSession, IDisposable
{
    const int Longest = 1400; // bytes in one command; the server hangs up a little above this

    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _edit = new(1, 1), _nudge = new(0, 1);
    readonly Func<CancellationToken, Task<Func<string, CancellationToken, Task<string>>>> _connect;
    readonly string _mc;
    readonly bool _plugins;
    /// <summary>Items a moment before the latest look, and people who just left: a death empties the pockets before anyone can ask.</summary>
    readonly ConcurrentDictionary<string, (JsonObject inv, JsonObject ender, DateTime at)> _before = new();
    readonly ConcurrentDictionary<string, (Player player, DateTime at)> _gone = new();
    volatile Func<string, CancellationToken, Task<string>>? _ask;
    RconClient? _rcon;

    /// <summary>The commands it needs came with Minecraft 1.13.</summary>
    public static bool Works(ServerConfig c) => c.McVersion.Length > 0 && ServerTypes.Compare(c.McVersion, "1.13") >= 0;

    public static ConsoleLink Start(ServerInstance s, Hub hub)
    {
        var link = new ConsoleLink(s, hub);
        _ = Task.Run(link.LoopAsync);
        return link;
    }

    ConsoleLink(ServerInstance s, Hub hub) : this(s, hub, null) { }

    /// <param name="connect">Tests put their own console here.</param>
    internal ConsoleLink(ServerInstance s, Hub hub, Func<string, CancellationToken, Task<string>>? console) : base(null, s, hub)
    {
        _mc = s.Config.McVersion;
        _plugins = ServerTypes.AddonDir(s.Config) == "plugins";
        _connect = console != null ? _ => Task.FromResult(console) : async ct =>
        {
            var props = s.Props();
            var rcon = await RconClient.ConnectAsync("127.0.0.1", props.GetInt("rcon.port", 25575), props.Get("rcon.password") ?? "", ct);
            _rcon?.Dispose(); // the one before, if an answer that never came ended it
            _rcon = rcon;
            return rcon.CommandAsync;
        };
    }

    public void Dispose()
    {
        _stop.Cancel();
        _rcon?.Dispose();
    }

    /// <summary>Somebody joined, left or died: look now instead of at the next round.</summary>
    public void Nudge()
    {
        try { if (_nudge.CurrentCount == 0) _nudge.Release(); }
        catch (SemaphoreFullException) { }
    }

    bool Has(string version) => ServerTypes.Compare(_mc, version) >= 0;
    /// <summary>Plugins like EssentialsX put their own command in front of Minecraft's; this asks for the game's.</summary>
    string Own(string command) => _plugins ? "minecraft:" + command : command;

    /// <summary>
    /// Some servers write every command that comes in this way into their log. HostPilot's own questions would bury the
    /// rest, so they're left out of the Console page, and asked less often to keep the file small.
    /// </summary>
    public bool Logged { get; private set; }

    [GeneratedRegex(@"\]: \[?Rcon(?: issued server command)?: /?(?:minecraft:)?(?:list uuids|execute as @a run (?:data get|attribute)|data get entity|tick query|mspt|tps|(?:neo)?forge tps)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OwnQuestion();
    public bool Mine(string line)
    {
        if (!line.Contains("Rcon", StringComparison.OrdinalIgnoreCase) || !OwnQuestion().IsMatch(line)) return false;
        return Logged = true;
    }

    // ---------- the rounds ----------

    async Task LoopAsync()
    {
        var ct = _stop.Token;
        for (var round = 0; !ct.IsCancellationRequested; round++)
        {
            var watched = _hub.Watched || _server.Scripts.Any;
            try
            {
                await RoundAsync(round, watched, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or InvalidOperationException or OperationCanceledException or ObjectDisposedException)
            {
                // The server is busy, restarting its console, or gone (then Dispose ends this): start over with a new connection.
                _ask = null;
                _rcon?.Dispose();
            }
            catch (Exception e) { _server.AppendLog([$"[HostPilot] Couldn't read the players: {e.Message}"]); }
            var pause = watched ? Logged ? 6 : 2.5 : Logged ? 60 : 20;
            try { await _nudge.WaitAsync(TimeSpan.FromSeconds(pause), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    async Task<string> AskAsync(string command, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var ask = _ask ??= await _connect(limit.Token);
        return await ask(command, limit.Token);
    }

    internal async Task RoundAsync(int round, bool watched, CancellationToken ct = default)
    {
        if (round == 0) Handle(new JsonObject { ["t"] = "hello", ["mc"] = _mc });
        var online = Online(await AskAsync(Own("list uuids"), ct));
        var sameFaces = online.Count == Players.Count && online.All(o => Players.ContainsKey(o.uuid));
        foreach (var (key, p) in Players)
            if (online.All(o => o.uuid != key)) _gone[key] = (p, DateTime.UtcNow);
        foreach (var (key, g) in _gone)
            if (DateTime.UtcNow - g.at > TimeSpan.FromMinutes(2)) _gone.TryRemove(key, out _);
        if (online.Count > 0) await PlayersAsync(online, full: !sameFaces || !watched || round % 4 == 0, ct);
        else if (!sameFaces || round == 0) Handle(new JsonObject { ["t"] = "players", ["players"] = new JsonArray() });

        if (online.Count > 0 && (!sameFaces || !watched || round % 2 == 0)) await ItemsAsync(online, ender: !sameFaces || !watched || round % 4 == 0, ct);
        if (online.Count > 0 && round % 12 == 0)
            foreach (var (_, uuid) in online)
                if (PlayerDirectory.SavedStats(_server, uuid) is { } stats && !JsonNode.DeepEquals(stats, Players.GetValueOrDefault(uuid)?.Stats))
                    Handle(new JsonObject { ["t"] = "stats", ["uuid"] = uuid, ["stats"] = stats });
        if (watched ? round % 2 == 0 : true) await PerfAsync(online.Count, ct);
    }

    [GeneratedRegex(@"([.\w]{1,17}) \(([0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12})\)")] private static partial Regex NameAndId();

    internal static List<(string name, string uuid)> Online(string reply) =>
        NameAndId().Matches(reply).Select(m => (m.Groups[1].Value, m.Groups[2].Value.ToLowerInvariant())).DistinctBy(p => p.Item2).ToList();

    // ---------- where everyone is ----------

    async Task<Dictionary<string, Nbt>> EveryoneAsync(string path, List<(string name, string uuid)> online, CancellationToken ct) =>
        Answers(await AskAsync(Own($"execute as @a run data get entity @s {path}"), ct), online.Select(o => o.name).ToList());

    [GeneratedRegex(@"\G(?:-?\d+\.\d+(?:E-?\d+)?[fd]?|-?\d+[bsL]?)")] private static partial Regex Bare();
    const string Says = " has the following entity data: ";

    /// <summary>
    /// The console's answer for everyone at once: "Steve has the following entity data: 20.0f" for each player, with nothing
    /// in between. Names can come with a team's prefix; players without such data get an error line, which is skipped.
    /// </summary>
    internal static Dictionary<string, Nbt> Answers(string reply, IReadOnlyList<string> names)
    {
        var found = new Dictionary<string, Nbt>(StringComparer.Ordinal);
        for (int at = 0, next; (next = reply.IndexOf(Says, at, StringComparison.Ordinal)) >= 0;)
        {
            var shown = reply[at..next];
            at = next + Says.Length;
            // The next answer follows with nothing in between ("20.0fSam has…"), so a bare number has to end by its own shape.
            Nbt? value;
            if (at < reply.Length && reply[at] is '[' or '{' or '"' or '\'') value = Nbt.Parse(reply, ref at);
            else if (Bare().Match(reply, at) is { Success: true } n) (value, at) = (Nbt.Parse(n.Value), at + n.Length);
            else continue;
            if (value == null) continue;
            var name = names.Where(n => shown.EndsWith(n, StringComparison.Ordinal)).MaxBy(n => n.Length)
                       ?? names.Where(n => shown.Contains(n, StringComparison.Ordinal)).MaxBy(n => n.Length)
                       ?? (names.Count == 1 ? names[0] : null);
            if (name != null) found.TryAdd(name, value);
        }
        return found;
    }

    static readonly string[] Modes = ["survival", "creative", "adventure", "spectator"];

    async Task PlayersAsync(List<(string name, string uuid)> online, bool full, CancellationToken ct)
    {
        var pos = await EveryoneAsync("Pos", online, ct);
        var dim = await EveryoneAsync("Dimension", online, ct);
        var health = await EveryoneAsync("Health", online, ct);
        var food = await EveryoneAsync("foodLevel", online, ct);
        Dictionary<string, Nbt>? saturation = null, level = null, progress = null, mode = null, effects = null;
        Dictionary<string, double>? most = null;
        if (full)
        {
            saturation = await EveryoneAsync("foodSaturationLevel", online, ct);
            level = await EveryoneAsync("XpLevel", online, ct);
            progress = await EveryoneAsync("XpP", online, ct);
            mode = await EveryoneAsync("playerGameType", online, ct);
            effects = await EveryoneAsync(Has("1.20.2") ? "active_effects" : "ActiveEffects", online, ct);
            if (Has("1.16"))
                most = MaxHealth(await AskAsync(Own($"execute as @a run attribute @s minecraft:{(Has("1.21.2") ? "" : "generic.")}max_health get"), ct), online.Select(o => o.name).ToList());
        }
        Dictionary<string, string>? addresses = null;
        var list = new JsonArray();
        foreach (var (name, uuid) in online)
        {
            var o = Players.GetValueOrDefault(uuid)?.Info?.DeepClone() as JsonObject ?? new JsonObject { ["uuid"] = uuid, ["name"] = name, ["maxHealth"] = 20, ["effects"] = new JsonArray() };
            void Put(string key, double? v, int digits = 1) { if (v is { } n && double.IsFinite(n)) o[key] = Math.Round(n, digits); }
            if (pos.GetValueOrDefault(name) is { Items.Count: 3 } at)
            {
                Put("x", at.Items[0].AsNumber); Put("y", at.Items[1].AsNumber); Put("z", at.Items[2].AsNumber);
            }
            if (Dimension(dim.GetValueOrDefault(name)) is { } where) o["dim"] = where;
            Put("health", health.GetValueOrDefault(name)?.AsNumber);
            if (food.GetValueOrDefault(name)?.AsInt is { } f) o["food"] = f;
            if (full)
            {
                Put("saturation", saturation!.GetValueOrDefault(name)?.AsNumber);
                if (level!.GetValueOrDefault(name)?.AsInt is { } l) o["xpLevel"] = l;
                Put("xpProgress", progress!.GetValueOrDefault(name)?.AsNumber, 2);
                if (mode!.GetValueOrDefault(name)?.AsInt is >= 0 and < 4 and var m) o["gamemode"] = Modes[m];
                Put("maxHealth", most?.TryGetValue(name, out var max) == true ? max : null);
                o["effects"] = new JsonArray((effects!.GetValueOrDefault(name)?.Items ?? []).Select(Effect).OfType<string>().Select(e => (JsonNode)e).ToArray());
            }
            if (o["ip"] == null && (_server.JoinedFrom(name) ?? (addresses ??= LagReport.Addresses(_server.Log())).GetValueOrDefault(name)) is { } ip) o["ip"] = ip;
            list.Add(o);
        }
        // Someone who left in the middle of the round has no place: they're dropped next time round.
        Handle(new JsonObject { ["t"] = "players", ["players"] = list });
    }

    static string? Dimension(Nbt? d) => d?.AsText is { } t ? t.Contains(':') ? t : "minecraft:" + t : d?.AsInt switch
    { 0 => "minecraft:overworld", -1 => "minecraft:the_nether", 1 => "minecraft:the_end", _ => null };

    static readonly string[] OldEffects = ["", "Speed", "Slowness", "Haste", "Mining Fatigue", "Strength", "Instant Health", "Instant Damage", "Jump Boost",
        "Nausea", "Regeneration", "Resistance", "Fire Resistance", "Water Breathing", "Invisibility", "Blindness", "Night Vision", "Hunger", "Weakness",
        "Poison", "Wither", "Health Boost", "Absorption", "Saturation", "Glowing", "Levitation", "Luck", "Unluck", "Slow Falling", "Conduit Power",
        "Dolphin's Grace", "Bad Omen", "Hero of the Village", "Darkness"];

    static string? Effect(Nbt e) => e["id"]?.AsText is { } id ? GameItem.Nice(id)
        : e["Id"]?.AsInt is { } n && n > 0 && n < OldEffects.Length ? OldEffects[n] : null;

    [GeneratedRegex(@"for entity (.*?) is (\d+(?:\.\d+)?)")] private static partial Regex Attribute();

    /// <summary>"Value of attribute Max Health for entity Steve is 20.0", once for each player.</summary>
    internal static Dictionary<string, double> MaxHealth(string reply, List<string> names)
    {
        var found = new Dictionary<string, double>();
        foreach (Match m in Attribute().Matches(reply))
            if (names.Where(n => m.Groups[1].Value.Contains(n)).MaxBy(n => n.Length) is { } name) found[name] = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return found;
    }

    // ---------- what everyone carries ----------

    async Task ItemsAsync(List<(string name, string uuid)> online, bool ender, CancellationToken ct)
    {
        var carried = await EveryoneAsync("Inventory", online, ct);
        var worn = Has("1.21.5") ? await EveryoneAsync("equipment", online, ct) : [];
        var chest = ender ? await EveryoneAsync("EnderItems", online, ct) : null;
        foreach (var (name, uuid) in online)
            if (carried.TryGetValue(name, out var list))
                Saw(uuid, GameItem.Inventory(list, worn.GetValueOrDefault(name)), chest?.TryGetValue(name, out var e) == true ? GameItem.Ender(e) : null);
    }

    void Saw(string uuid, JsonObject inv, JsonObject? ender)
    {
        if (!Players.TryGetValue(uuid, out var p)) return;
        ender ??= p.Ender.DeepClone().AsObject();
        if (JsonNode.DeepEquals(inv, p.Inv) && JsonNode.DeepEquals(ender, p.Ender)) return;
        if (p.Inv.Count > 0 || p.Ender.Count > 0) _before[uuid] = (p.Inv.DeepClone().AsObject(), p.Ender.DeepClone().AsObject(), DateTime.UtcNow);
        Handle(new JsonObject { ["t"] = "inv", ["uuid"] = uuid, ["full"] = true, ["inv"] = inv, ["ender"] = ender });
    }

    async Task LookAgainAsync(string name, string uuid, CancellationToken ct)
    {
        List<(string, string)> one = [(name, uuid)];
        async Task<Nbt?> Get(string path) => Answers(await AskAsync(Own($"data get entity {name} {path}"), ct), [name]).GetValueOrDefault(name);
        if (await Get("Inventory") is not { } list) return;
        var worn = Has("1.21.5") ? await Get("equipment") : null;
        Saw(uuid, GameItem.Inventory(list, worn), await Get("EnderItems") is { } e ? GameItem.Ender(e) : null);
    }

    public override Player? Known(string uuid, string name) =>
        base.Known(uuid, name) ?? _gone.Values.Select(g => g.player).FirstOrDefault(p => p.Uuid == uuid || string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>What someone had on them when they died: the look before, if the latest one was already after the drop.</summary>
    public (JsonObject inv, JsonObject ender)? AtDeath(string name)
    {
        if (Known("", name) is not { } p) return null;
        return _before.TryGetValue(p.Uuid, out var b) && DateTime.UtcNow - b.at < TimeSpan.FromSeconds(15) && p.Inv.Count < b.inv.Count
            ? (b.inv, b.ender) : (p.Inv, p.Ender);
    }

    // ---------- how fast it runs ----------

    int _way; // 0 not tried, 1 /tick query, 2 Paper's /mspt and /tps, 3 /forge tps, -1 this server can't say
    DateTime _emptySince = DateTime.UtcNow;

    async Task PerfAsync(int players, CancellationToken ct)
    {
        if (players > 0) _emptySince = DateTime.MaxValue;
        else if (_emptySince == DateTime.MaxValue) _emptySince = DateTime.UtcNow;
        if (_way == -1) return;
        JsonObject? perf = null;
        if (_way is 0 or 1 && Has("1.20.3")) { perf = Tick(await AskAsync(Own("tick query"), ct)); if (perf != null) _way = 1; }
        if (perf == null && _way is 0 or 2 && _plugins)
        { perf = Paper(await AskAsync("mspt", ct), await AskAsync("tps", ct)); if (perf != null) _way = 2; }
        if (perf == null && _way is 0 or 3 && _server.Config.Loader is "forge" or "neoforge")
        { perf = Forge(await AskAsync($"{_server.Config.Loader} tps", ct)) ?? (_way == 0 ? Forge(await AskAsync("forge tps", ct)) : null); if (perf != null) _way = 3; }
        if (perf == null) { if (_way == 0) _way = -1; return; }
        // Minecraft 1.21.2 and up stop the world after a minute without players; the last average stays, which would look like lag.
        if (players == 0 && Has("1.21.2") && _server.Props().GetInt("pause-when-empty-seconds", 60) is > 0 and var rest
            && DateTime.UtcNow - _emptySince > TimeSpan.FromSeconds(rest)) perf["paused"] = true;
        perf["t"] = "perf";
        Handle(perf);
    }

    [GeneratedRegex(@"Target tick rate: ([\d.,]+)")] private static partial Regex Target();
    [GeneratedRegex(@"Average time per tick: ([\d.,]+) ?ms")] private static partial Regex Average();
    [GeneratedRegex(@"§.")] private static partial Regex Colour();
    [GeneratedRegex(@"\d+(?:[.,]\d+)?")] private static partial Regex Number();
    [GeneratedRegex(@"Overall:?.*?Mean tick time: ([\d.,]+) ?ms\.? Mean TPS: ([\d.,]+)", RegexOptions.Singleline)] private static partial Regex OldForge();
    [GeneratedRegex(@"Overall:? ([\d.,]+) TPS \(([\d.,]+) ?ms/tick\)")] private static partial Regex NewForge();

    static double D(string s) => double.TryParse(s.Trim('.', ',').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    static JsonObject Perf(double mspt, double tps, double target = 20) => new()
        { ["mspt"] = Math.Round(mspt, 1), ["tps"] = Math.Round(Math.Min(tps, target), 1), ["target"] = target };

    internal static JsonObject? Tick(string reply)
    {
        if (Average().Match(reply) is not { Success: true } a) return null;
        var target = Target().Match(reply) is { Success: true } t && D(t.Groups[1].Value) is > 0 and var r ? r : 20;
        var mspt = D(a.Groups[1].Value);
        var perf = Perf(mspt, mspt > 0 ? 1000 / mspt : target, target);
        if (reply.Contains("is frozen")) perf["frozen"] = true;
        if (reply.Contains("is sprinting")) { perf["sprinting"] = true; perf["tps"] = Math.Round(mspt > 0 ? 1000 / mspt : target, 1); }
        return perf;
    }

    internal static JsonObject? Paper(string mspt, string tps)
    {
        (mspt, tps) = (Colour().Replace(mspt, ""), Colour().Replace(tps, ""));
        // "Server tick times (avg/min/max) from last 5s, 10s, 1m: ◴ 1.2/0.9/3.4, …" and "TPS from last 1m, 5m, 15m: 20.0, 20.0, 20.0"
        if (mspt.IndexOf(':') is not (> 0 and var a) || tps.IndexOf(':') is not (> 0 and var b)) return null;
        if (Number().Match(mspt, a) is not { Success: true } ms || Number().Match(tps, b) is not { Success: true } t) return null;
        var ticks = D(t.Value);
        return ticks > 0 ? Perf(D(ms.Value), Math.Min(ticks, D(ms.Value) is > 50 and var slow ? 1000 / slow : 20)) : null;
    }

    internal static JsonObject? Forge(string reply) =>
        OldForge().Match(reply) is { Success: true } o ? Perf(D(o.Groups[1].Value), D(o.Groups[2].Value))
        : NewForge().Match(reply) is { Success: true } n ? Perf(D(n.Groups[2].Value), D(n.Groups[1].Value)) : null;

    // ---------- what the panel asks for ----------

    public override async Task<JsonNode?> RequestAsync(JsonObject m, CancellationToken ct = default)
    {
        var op = (string?)m["op"];
        switch (op)
        {
            case "settings": return null; // only the mod keeps a copy of these
            case "items":
                return new JsonArray((await Icons.MapAsync(_mc, ct)).Select(i => "minecraft:" + i.Key).Order(StringComparer.Ordinal).Select(i => (JsonNode)i).ToArray());
            case "describe":
                return GameItem.View(GameItem.FromRaw(Item(m), _mc));
            case "complete": return await CompleteAsync((string?)m["text"] ?? "", ct);
        }

        var uuid = ((string?)m["uuid"] ?? "").ToLowerInvariant();
        await _edit.WaitAsync(ct);
        try
        {
            if (!Players.TryGetValue(uuid, out var p) || p.Name.Length == 0) return PlayerFile.Do(_server, op, uuid, m);
            var name = PlayerLines.IsName(p.Name) ? p.Name : throw new InvalidOperationException("That player's name can't be used in a command.");
            try { return await OnlineAsync(op, name, uuid, m, ct); }
            finally { Nudge(); }
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or OperationCanceledException or ObjectDisposedException)
        {
            _ask = null;
            throw new InvalidOperationException("The server didn't answer in time.");
        }
        finally { _edit.Release(); }
    }

    static JsonObject Item(JsonObject m) => m["item"] as JsonObject ?? throw new InvalidOperationException("No item was picked.");
    static int Int(JsonObject m, string key) => (int?)GameItem.Number(m[key]) ?? throw new InvalidOperationException("Something is missing in that request.");
    static bool Ender(JsonObject m, string key) => (string?)m[key] == "ender";

    async Task<JsonNode?> OnlineAsync(string? op, string name, string uuid, JsonObject m, CancellationToken ct)
    {
        async Task<JsonNode?> Say(string command, string expect)
        {
            var reply = (await AskAsync(command, ct)).Trim();
            if (!reply.Contains(expect, StringComparison.OrdinalIgnoreCase)) throw Refused(reply);
            return null;
        }
        switch (op)
        {
            case "inventory":
                await LookAgainAsync(name, uuid, ct);
                return new JsonObject { ["inv"] = Players[uuid].Inv.DeepClone(), ["ender"] = Players[uuid].Ender.DeepClone() };
            case "setSlot":
            {
                var (ender, slot) = (Ender(m, "where"), Int(m, "slot"));
                PlayerFile.Check(ender, slot);
                await PutAsync(name, ender, slot, m["item"] is JsonObject raw ? GameItem.FromRaw(raw, _mc) : null, ct);
                await LookAgainAsync(name, uuid, ct);
                return null;
            }
            case "move":
            {
                var (a, b) = ((ender: Ender(m, "fromWhere"), slot: Int(m, "from")), (ender: Ender(m, "toWhere"), slot: Int(m, "to")));
                PlayerFile.Check(a.ender, a.slot); PlayerFile.Check(b.ender, b.slot);
                if (a == b) return null;
                await LookAgainAsync(name, uuid, ct); // the panel's picture can be a few seconds old
                try { await SwapAsync(name, uuid, a, b, ct); }
                finally { await LookAgainAsync(name, uuid, ct); }
                return null;
            }
            case "setAll":
            {
                await LookAgainAsync(name, uuid, ct);
                var now = Players[uuid];
                var problems = new List<string>();
                foreach (var (ender, want, have) in new[] { (false, m["inv"]!.AsObject(), now.Inv.DeepClone().AsObject()), (true, m["ender"]!.AsObject(), now.Ender.DeepClone().AsObject()) })
                    for (var slot = 0; slot < (ender ? 27 : 41); slot++)
                    {
                        var (w, h) = (want[slot.ToString()] as JsonObject, have[slot.ToString()]?["raw"] as JsonObject);
                        if (w == null && h == null || w != null && h != null && (string?)w["snbt"] is { } same && same == (string?)h["snbt"] && (int?)GameItem.Number(w["count"]) == (int?)GameItem.Number(h["count"])) continue;
                        try { await PutAsync(name, ender, slot, w == null ? null : GameItem.FromRaw(w, _mc), ct); }
                        catch (InvalidOperationException e) { problems.Add($"{(w == null ? "a slot" : GameItem.Nice((string?)w["id"] ?? "item"))}: {e.Message}"); }
                    }
                await LookAgainAsync(name, uuid, ct);
                return problems.Count == 0 ? null : throw new InvalidOperationException($"Put back everything but {problems.Count}: {string.Join(" ", problems.Take(3))}");
            }
            case "give":
            {
                var (item, count) = GameItem.ForCommand(GameItem.FromRaw(Item(m), _mc));
                await Say(Own($"give {name} {item} {count}"), "Gave");
                await LookAgainAsync(name, uuid, ct);
                return null;
            }
            case "tp":
            {
                var dim = (string?)m["dim"] ?? "minecraft:overworld";
                if (!GameItem.IsId(dim)) throw new InvalidOperationException("Unknown dimension.");
                string N(string key) => (GameItem.Number(m[key]) ?? throw new InvalidOperationException("Something is missing in that request.")).ToString("0.###", CultureInfo.InvariantCulture);
                return await Say(Own($"execute in {dim} run tp {name} {N("x")} {N("y")} {N("z")}"), "Teleported");
            }
            case "tpTo":
                var target = Players.GetValueOrDefault(((string?)m["target"] ?? "").ToLowerInvariant())?.Name;
                if (!PlayerLines.IsName(target)) throw new InvalidOperationException("They're not online.");
                return await Say(Own($"tp {name} {target}"), "Teleported");
            case "heal": return await Say(Own($"effect give {name} minecraft:instant_health 1 10 true"), "Applied");
            case "feed": return await Say(Own($"effect give {name} minecraft:saturation 1 19 true"), "Applied");
            case "xp": return await Say(Own($"{(Has("1.16") ? "experience" : "xp")} set {name} {Math.Clamp(Int(m, "level"), 0, 100_000)} levels"), "Set");
            case "gamemode":
                var mode = (string?)m["mode"];
                if (!Modes.Contains(mode)) throw new InvalidOperationException("Unknown game mode.");
                await AskAsync(Own($"gamemode {mode} {name}"), ct); // already in that mode: no answer at all
                return null;
            case "clearEffects":
                await AskAsync(Own($"effect clear {name}"), ct); // no effects to clear counts as done
                return null;
            case "kick":
                var reason = ((string?)m["reason"] ?? "").ReplaceLineEndings(" ").Trim();
                return await Say(Own($"kick {name} {(reason.Length == 0 ? "Kicked by the server owner." : reason.Length > 200 ? reason[..200] : reason)}"), "Kicked");
            default: throw new InvalidOperationException($"Unknown request: {op}");
        }
    }

    static InvalidOperationException Refused(string reply) =>
        new(reply.Length == 0 ? "The server didn't do it, and didn't say why." : $"The server said: {(reply.Length > 200 ? reply[..200] + "…" : reply)}");

    // ---------- changing items ----------

    internal static string SlotName(bool ender, int slot) => ender ? $"enderchest.{slot}" : slot switch
    {
        < 9 => $"hotbar.{slot}", < 36 => $"inventory.{slot - 9}",
        GameItem.Feet => "armor.feet", GameItem.Legs => "armor.legs", GameItem.Chest => "armor.chest", GameItem.Head => "armor.head", _ => "weapon.offhand",
    };

    async Task DoAsync(string command, string expect, CancellationToken ct)
    {
        var reply = await AskAsync(Own(command), ct);
        if (!reply.Contains(expect, StringComparison.OrdinalIgnoreCase)) throw Refused(reply.Trim());
    }

    static bool Fits(string command) => Encoding.UTF8.GetByteCount(command) <= Longest;

    async Task PutAsync(string name, bool ender, int slot, Nbt? item, CancellationToken ct)
    {
        var (text, count) = item == null ? ("minecraft:air", 1) : GameItem.ForCommand(item);
        var command = Has("1.17") ? $"item replace entity {name} {SlotName(ender, slot)} with {text} {count}" : $"replaceitem entity {name} {SlotName(ender, slot)} {text} {count}";
        if (Fits(command)) { await DoAsync(command, "Replaced", ct); return; }
        if (!Has("1.17")) throw new InvalidOperationException("This item holds too much for the console of this Minecraft version.");
        // A full shulker box or a long book: too much for one command, so it's put together in pieces first.
        try
        {
            await DoAsync("data modify storage hostpilot:hand item set value {}", "Modified", ct);
            await BuildAsync("item", item!, ct);
            await WithHandAsync(name, async hand =>
            {
                await DoAsync($"data modify entity {hand} {(Has("1.21.5") ? "equipment.mainhand" : "HandItems[0]")} set from storage hostpilot:hand item", "Modified", ct);
                await DoAsync($"item replace entity {name} {SlotName(ender, slot)} from entity {hand} weapon.mainhand", "Replaced", ct);
            }, ct);
        }
        finally { await AskAsync(Own("data remove storage hostpilot:hand item"), CancellationToken.None); }
    }

    /// <summary>Writes a value into the game's own scratch storage, in as many commands as it takes.</summary>
    internal async Task BuildAsync(string path, Nbt value, CancellationToken ct)
    {
        var whole = $"data modify storage hostpilot:hand {path} set value {value}";
        if (Fits(whole)) { await DoAsync(whole, "Modified", ct); return; }
        if (value.Type == Nbt.Kind.Map)
        {
            await DoAsync($"data modify storage hostpilot:hand {path} set value {{}}", "", ct);
            foreach (var (k, v) in value.Entries) await BuildAsync($"{path}.{Nbt.KeyText(k)}", v, ct);
            return;
        }
        if (value.Type == Nbt.Kind.Text) throw new InvalidOperationException("One text on this item is too long to send through the console.");
        await DoAsync($"data modify storage hostpilot:hand {path} set value {(value.Type switch { Nbt.Kind.Bytes => "[B;]", Nbt.Kind.Ints => "[I;]", Nbt.Kind.Longs => "[L;]", _ => "[]" })}", "", ct);
        foreach (var v in value.Items)
        {
            var add = $"data modify storage hostpilot:hand {path} append value {v}";
            if (Fits(add)) { await DoAsync(add, "Modified", ct); continue; }
            await DoAsync($"data modify storage hostpilot:hand {path} append value {(v.Type == Nbt.Kind.Map ? "{}" : v.Type == Nbt.Kind.Text ? "\"\"" : "[]")}", "Modified", ct);
            await BuildAsync(path + "[-1]", v, ct);
        }
    }

    /// <summary>An invisible armour stand at the player's feet holds one item for a moment. It's emptied and gone right after.</summary>
    async Task WithHandAsync(string name, Func<string, Task> use, CancellationToken ct)
    {
        const string hand = "@e[type=minecraft:armor_stand,tag=hostpilot_hand,limit=1]";
        await DoAsync($"execute at {name} run summon minecraft:armor_stand ~ ~ ~ {{Marker:1b,Invisible:1b,NoGravity:1b,Invulnerable:1b,Tags:[\"hostpilot_hand\"]}}", "Summoned", ct);
        try { await use(hand); }
        finally
        {
            try { await AskAsync(Own($"item replace entity {hand} weapon.mainhand with minecraft:air"), CancellationToken.None); }
            finally { await AskAsync(Own("kill @e[type=minecraft:armor_stand,tag=hostpilot_hand]"), CancellationToken.None); }
        }
    }

    async Task SwapAsync(string name, string uuid, (bool ender, int slot) a, (bool ender, int slot) b, CancellationToken ct)
    {
        JsonObject? At((bool ender, int slot) s) => (s.ender ? Players[uuid].Ender : Players[uuid].Inv)[s.slot.ToString()]?["raw"] as JsonObject;
        var (first, second) = (At(a), At(b));
        if (first == null) throw new InvalidOperationException("That item isn't there any more.");
        string From((bool ender, int slot) s) => SlotName(s.ender, s.slot);
        if (!Has("1.17"))
        {
            var (x, y) = (GameItem.FromRaw(first, _mc), second == null ? null : GameItem.FromRaw(second, _mc)); // both readable before either is touched
            await PutAsync(name, b.ender, b.slot, x, ct);
            await PutAsync(name, a.ender, a.slot, y, ct);
            return;
        }
        if (second == null)
        {
            await DoAsync($"item replace entity {name} {From(b)} from entity {name} {From(a)}", "Replaced", ct);
            await DoAsync($"item replace entity {name} {From(a)} with minecraft:air", "Replaced", ct);
            return;
        }
        await WithHandAsync(name, async hand =>
        {
            await DoAsync($"item replace entity {hand} weapon.mainhand from entity {name} {From(b)}", "Replaced", ct);
            await DoAsync($"item replace entity {name} {From(b)} from entity {name} {From(a)}", "Replaced", ct);
            await DoAsync($"item replace entity {name} {From(a)} from entity {hand} weapon.mainhand", "Replaced", ct);
        }, ct);
    }

    // ---------- finishing a command while it's typed ----------

    List<string>? _commands;

    static readonly Dictionary<string, string[]> Next = new()
    {
        ["gamemode"] = Modes, ["defaultgamemode"] = Modes, ["difficulty"] = ["peaceful", "easy", "normal", "hard"], ["weather"] = ["clear", "rain", "thunder"],
        ["time"] = ["set", "add", "query"], ["time set"] = ["day", "noon", "night", "midnight"], ["whitelist"] = ["on", "off", "list", "add", "remove", "reload"],
        ["effect"] = ["give", "clear"], ["tick"] = ["query", "rate", "freeze", "unfreeze", "step", "sprint"], ["save-all"] = ["flush"], ["worldborder"] = ["get", "set", "center", "add"],
    };

    [GeneratedRegex(@"/([a-z0-9_:.-]+)", RegexOptions.IgnoreCase)] private static partial Regex Slash();

    async Task<JsonNode?> CompleteAsync(string text, CancellationToken ct)
    {
        var start = text.LastIndexOf(' ') + 1;
        var (before, word) = (text[..start].TrimEnd(), text[start..]);
        IEnumerable<string> from;
        if (before.Length == 0)
        {
            _commands ??= Slash().Matches(await AskAsync(Own("help"), ct)).Select(m => m.Groups[1].Value).Where(c => !c.StartsWith("minecraft:")).Distinct().Order(StringComparer.Ordinal).ToList();
            from = _commands;
        }
        else from = (Next.GetValueOrDefault(before) ?? []).Concat(before.Contains(' ') || !Next.ContainsKey(before) || before == "gamemode" ? Players.Values.Select(p => p.Name).Order(StringComparer.OrdinalIgnoreCase) : []);
        if (before.Split(' ') is ["give", _] && Json.ReadNode(Path.Combine(Icons.Dir(_mc), "icons.json")) is JsonObject known) from = known.Select(i => "minecraft:" + i.Key);
        var a = new JsonArray();
        foreach (var s in from.Where(s => word.Length > 0 || before.Length > 0)
                     .Where(s => s.StartsWith(word, StringComparison.OrdinalIgnoreCase) || s.StartsWith("minecraft:") && s.AsSpan(10).StartsWith(word, StringComparison.OrdinalIgnoreCase)).Take(50))
            a.Add(new JsonObject { ["text"] = s, ["start"] = start, ["end"] = text.Length });
        return a;
    }
}

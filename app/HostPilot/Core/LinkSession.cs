using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// The live connection from one server's HostPilot Link mod. Keeps the latest state of every online
/// player (position, inventory, ender chest, stats) and forwards edits from the panel.
/// </summary>
public class LinkSession
{
    public sealed class Player
    {
        public string Uuid { get; init; } = "";
        public string Name { get; set; } = "";
        public JsonObject? Info { get; set; }
        /// <summary>Never changed in place: the panel can be reading it. News comes as a new one.</summary>
        public JsonObject Inv { get; internal set; } = new();
        public JsonObject Ender { get; internal set; } = new();
        public JsonObject? Stats { get; set; }
    }

    readonly WebSocket? _ws; // none for a ConsoleLink, which asks the server's console instead
    protected readonly ServerInstance _server;
    protected readonly Hub _hub;
    readonly SemaphoreSlim _send = new(1, 1);
    readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    long _nextId;

    public ConcurrentDictionary<string, Player> Players { get; } = new();
    public string? McVersion { get; private set; }
    public double Mspt { get; private set; }
    public double Tps { get; private set; }
    public JsonObject? Perf { get; private set; }

    public LinkSession(WebSocket? ws, ServerInstance server, Hub hub)
    {
        _ws = ws;
        _server = server;
        _hub = hub;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        var msg = new MemoryStream();
        try
        {
            while (_ws!.State == WebSocketState.Open)
            {
                var r = await _ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                msg.Write(buf, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var node = JsonNode.Parse(msg.ToArray()) as JsonObject;
                msg.SetLength(0);
                if (node == null) continue;
                try { Handle(node); }
                // One message that can't be used (a full disk while noting a death, say) is no reason to lose sight of everybody.
                catch (Exception e) when (e is not OperationCanceledException) { _server.AppendLog([$"[HostPilot] Something about the players couldn't be handled: {e.Message}"]); }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or JsonException) { }
        finally
        {
            foreach (var p in _pending.Values) p.TrySetException(new InvalidOperationException("The server disconnected."));
        }
    }

    /// <summary>A player by id or name, for events that only carry one of them.</summary>
    public virtual Player? Known(string uuid, string name) =>
        Players.GetValueOrDefault(uuid) ?? Players.Values.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    protected void Handle(JsonObject m)
    {
        switch ((string?)m["t"])
        {
            case "hello":
                McVersion = (string?)m["mc"];
                _ = PushSettingsAsync();
                break;
            case "players":
            {
                var online = new HashSet<string>();
                foreach (var info in m["players"]!.AsArray().OfType<JsonObject>())
                {
                    var uuid = (string)info["uuid"]!;
                    online.Add(uuid);
                    var p = Players.GetOrAdd(uuid, u => new Player { Uuid = u });
                    p.Name = (string?)info["name"] ?? p.Name;
                    p.Info = info;
                }
                foreach (var gone in Players.Keys.Where(k => !online.Contains(k)).ToList()) Players.TryRemove(gone, out _);
                _server.SetPlayers(Players.Values.Select(p => p.Name).Order(StringComparer.OrdinalIgnoreCase).ToList());
                _server.LockNames(Players.Values);
                _hub.Broadcast(new { t = "players", id = _server.Id, players = m["players"] });
                break;
            }
            case "inv":
            {
                var uuid = (string)m["uuid"]!;
                var p = Players.GetOrAdd(uuid, u => new Player { Uuid = u });
                var full = (bool?)m["full"] == true;
                p.Inv = Apply(p.Inv, m["inv"]!.AsObject(), full);
                p.Ender = Apply(p.Ender, m["ender"]!.AsObject(), full);
                _hub.Broadcast(new { t = "inv", id = _server.Id, uuid, full, inv = m["inv"], ender = m["ender"] });
                break;
            }
            case "stats":
            {
                var uuid = (string)m["uuid"]!;
                if (Players.TryGetValue(uuid, out var p)) p.Stats = m["stats"]!.AsObject();
                _hub.Broadcast(new { t = "pstats", id = _server.Id, uuid, stats = m["stats"] });
                break;
            }
            case "perf":
                Mspt = (double?)m["mspt"] ?? 0;
                Tps = (double?)m["tps"] ?? 0;
                m.Remove("t");
                Perf = m; // also target tick rate and /tick freeze/sprint/step, pause and stall states (Link 1.1+)
                _hub.Broadcast(new { t = "perf", id = _server.Id, perf = m });
                break;
            case "event":
                _server.OnLinkEvent(m);
                _hub.Broadcast(new { t = "event", id = _server.Id, ev = m });
                break;
            case "reply":
                if (_pending.TryRemove((long)m["id"]!, out var tcs))
                {
                    if ((bool?)m["ok"] == true) tcs.TrySetResult(m["data"]?.DeepClone());
                    else tcs.TrySetException(new InvalidOperationException((string?)m["error"] ?? "The server refused."));
                }
                break;
        }
    }

    static JsonObject Apply(JsonObject now, JsonObject changes, bool full)
    {
        var target = full ? [] : now.DeepClone().AsObject();
        foreach (var (slot, item) in changes)
        {
            if (item is null) target.Remove(slot);
            else target[slot] = item.DeepClone();
        }
        return target;
    }

    /// <summary>Ask the mod to do something; it answers on the server thread within a tick or two.</summary>
    public virtual async Task<JsonNode?> RequestAsync(JsonObject request, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        request["id"] = id;
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var bytes = Encoding.UTF8.GetBytes(request.ToJsonString());
        try
        {
            await _send.WaitAsync(ct);
            try { await _ws!.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException) { throw new InvalidOperationException("The server disconnected."); }
            finally { _send.Release(); }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using (timeout.Token.Register(() => tcs.TrySetException(new InvalidOperationException("The server didn't answer in time."))))
                return await tcs.Task;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    string? _lastSettings;

    /// <summary>Sends owners/guard settings; skipped when nothing changed unless forced.</summary>
    public Task PushSettingsAsync(bool force = true)
    {
        var settings = LinkSetup.Settings(_server);
        var text = settings.ToJsonString();
        if (!force && text == _lastSettings) return Task.CompletedTask;
        _lastSettings = text;
        return RequestAsync(new JsonObject { ["op"] = "settings", ["settings"] = settings })
            .ContinueWith(_ => { }, TaskScheduler.Default);
    }
}

using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>How HostPilot types commands into another game's server.</summary>
public enum GameTalk
{
    /// <summary>It takes none: stopping is Ctrl+C.</summary>
    None,
    /// <summary>A telnet port on 127.0.0.1 with no password (7 Days to Die).</summary>
    Telnet,
    /// <summary>Source RCON, the same as Minecraft's (Project Zomboid).</summary>
    Rcon,
    /// <summary>JSON over a WebSocket (Rust).</summary>
    WebRcon,
    /// <summary>Only its own window reads commands: HostPilot types them there, and answers show up in the log (Terraria).</summary>
    Keys,
}

/// <summary>Sends one command to a game's own console, whichever way it listens.</summary>
public static class GameConsole
{
    const string NotYet = "The server isn't ready for commands yet.";

    /// <summary>The console port and the secret in front of it only ever leave HostPilot for this PC.</summary>
    public static async Task<string> SendAsync(GameTalk talk, int port, string? secret, int pid, string command, CancellationToken ct = default)
    {
        if (command.Contains('\n') || command.Contains('\r')) throw new InvalidOperationException("One command per line.");
        switch (talk)
        {
            case GameTalk.Telnet: return await TelnetConsole.SendAsync(port, command, ct);
            case GameTalk.Rcon: return await RconAsync(port, secret ?? "", command, ct);
            case GameTalk.WebRcon: return await WebRconAsync(port, secret ?? "", command, ct);
            case GameTalk.Keys:
                if (!ConsoleCtrl.Type(pid, command)) throw new InvalidOperationException(NotYet);
                return "";
            default: throw new InvalidOperationException("HostPilot can't send commands to this game. Use the game's own admin tools.");
        }
    }

    static async Task<string> RconAsync(int port, string secret, string command, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        RconClient rcon;
        try { rcon = await RconClient.ConnectAsync("127.0.0.1", port, secret, limit.Token); }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { throw new InvalidOperationException(NotYet); }
        using (rcon)
        {
            // The server is closing (quit) or had nothing to say: the command still went through.
            try { return (await rcon.CommandAsync(command, limit.Token)).Trim(); }
            catch (Exception e) when (e is IOException or OperationCanceledException && !ct.IsCancellationRequested) { return ""; }
        }
    }

    static int _asked;

    static async Task<string> WebRconAsync(int port, string secret, string command, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        using var ws = new ClientWebSocket();
        ws.Options.Proxy = null; // it's this PC: never through a proxy
        try { await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/{Uri.EscapeDataString(secret)}"), limit.Token); }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException && !ct.IsCancellationRequested) { throw new InvalidOperationException(NotYet); }
        var id = 1000 + Interlocked.Increment(ref _asked) % 1_000_000;
        var ask = new JsonObject { ["Identifier"] = id, ["Message"] = command, ["Name"] = "HostPilot" };
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(ask.ToJsonString()), WebSocketMessageType.Text, true, limit.Token); }
        catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { throw new InvalidOperationException(NotYet); }
        try
        {
            // The server's whole log comes down the same line; the answer carries our number.
            while (await ReadAsync(ws, limit.Token) is { } text)
            {
                JsonObject? said;
                try { said = JsonNode.Parse(text) as JsonObject; }
                catch (JsonException) { continue; }
                if (said?["Identifier"] is JsonValue v && v.TryGetValue<int>(out var n) && n == id) return (said["Message"]?.ToString() ?? "").Trim();
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException && !ct.IsCancellationRequested) { /* quit closes the line, and some commands answer nothing */ }
        return "";
    }

    static async Task<string?> ReadAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[16384];
        using var all = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            all.Write(buf, 0, r.Count);
            if (all.Length > 4 << 20) return null;
            if (r.EndOfMessage) return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
        }
    }
}

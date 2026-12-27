using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// The host's own Discord bot, run from this PC: /status, /players, /start, /stop and /restart, chat both ways, and news of
/// a server in one channel. It connects out to Discord, so no port opens. The host makes the bot (free) and pastes its token.
/// Anyone can add a bot to their own Discord, so it only answers where the host linked a server to a channel.
/// </summary>
public static partial class DiscordBot
{
    /// <summary>In discord.json, beside HostPilot's settings: the token opens the bot, so it never goes to the panel or a report.</summary>
    public sealed class Saved
    {
        public string? Token { get; set; }
        /// <summary>Everybody in the channel may start a server. Stopping and restarting always take "Manage Server" in Discord.</summary>
        public bool AnyoneStarts { get; set; } = true;
    }

    /// <summary>Which channel a server is linked to, and what goes there. In the server's own config.</summary>
    public sealed class Link
    {
        public string Guild { get; set; } = "";
        public string Channel { get; set; } = "";
        public bool Chat { get; set; } = true;
        public bool Joins { get; set; } = true;
        /// <summary>/status says the address too. Off by default: a router address is the host's own.</summary>
        public bool Address { get; set; }
    }

    public sealed record Channel(string Id, string Name);
    public sealed record Guild(string Id, string Name, List<Channel> Channels);

    // Stand-ins for the tests.
    internal static string Api = "https://discord.com/api/v10";
    internal static string Gateway = "wss://gateway.discord.gg";
    internal static TimeSpan Retry = TimeSpan.FromSeconds(5), Gather = TimeSpan.FromMilliseconds(1200);

    const int Guilds = 1, Messages = 1 << 9, Contents = 1 << 15;
    const int ManageServer = 1 << 5;

    static string File => Path.Combine(Paths.Root, "discord.json");
    static readonly object Gate = new();
    static Saved? _saved;
    static ServerManager? _mgr;
    static CancellationTokenSource? _stop;
    static ClientWebSocket? _socket;
    static readonly SemaphoreSlim SendGate = new(1, 1);

    static readonly ConcurrentDictionary<string, JsonObject> Joined = new();

    /// <summary>"off", "connecting", "on" or "stuck" (Note says why, and it won't get better by itself).</summary>
    public static string State { get; private set; } = "off";
    public static string? Name { get; private set; }
    public static string? AppId { get; private set; }
    public static string? Note { get; private set; }
    /// <summary>False when "Message Content Intent" is off in Discord: then the bot can't read what people write.</summary>
    public static bool Reads { get; private set; } = true;

    public static Saved Settings
    {
        get { lock (Gate) return _saved ??= Json.ReadOrSetAside<Saved>(File) ?? new Saved(); }
    }

    internal static void Forget() { lock (Gate) _saved = null; }

    static void Save(Action<Saved> change)
    {
        var s = Settings;
        lock (Gate) { change(s); Json.Write(File, s); }
    }

    /// <summary>Where the bot is, and the channels it could write in.</summary>
    public static List<Guild> Where() => [.. Joined.Values.Select(g => new Guild((string)g["id"]!, (string?)g["name"] ?? "",
        [.. (g["channels"] as JsonArray ?? []).OfType<JsonObject>().Where(c => (int?)c["type"] is 0 or 5)
            .OrderBy(c => (int?)c["position"] ?? 0).Select(c => new Channel((string)c["id"]!, (string?)c["name"] ?? ""))]))
        .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The page on Discord where the host adds the bot to their own Discord: see channels and send messages, no more.</summary>
    public static string? AddLink => AppId == null ? null : $"https://discord.com/oauth2/authorize?client_id={AppId}&scope=bot+applications.commands&permissions=3072";

    // ---------- on and off ----------

    public static void Start(ServerManager mgr)
    {
        _mgr = mgr;
        if (Settings.Token is not { Length: > 0 } token) return;
        CancellationTokenSource stop;
        lock (Gate)
        {
            _stop?.Cancel();
            stop = _stop = new();
        }
        (State, Note, Reads) = ("connecting", null, true);
        _ = Task.Run(() => RunAsync(token, stop.Token));
    }

    [GeneratedRegex(@"^[\w-]{20,}\.[\w-]{4,}\.[\w-]{20,}$")]
    private static partial Regex TokenShape();

    /// <summary>Takes the token the host pasted, after asking Discord whose it is.</summary>
    public static async Task ConnectAsync(ServerManager mgr, string token)
    {
        token = token.Trim().Trim('"');
        if (token.StartsWith("Bot ", StringComparison.OrdinalIgnoreCase)) token = token[4..].Trim();
        if (!TokenShape().IsMatch(token)) throw new InvalidOperationException("That isn't a bot token. In Discord's developer page: your application, Bot, Reset Token, Copy.");
        using var req = Request(HttpMethod.Get, "/users/@me", null, token);
        using var res = await Http.Client.SendAsync(req);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException("Discord doesn't know that token. A reset makes the old one useless, so copy the newest.");
        res.EnsureSuccessStatusCode();
        Off();
        Save(s => s.Token = token);
        Start(mgr);
    }

    static void Off()
    {
        lock (Gate) { _stop?.Cancel(); _stop = null; }
        (State, Name, AppId, Note) = ("off", null, null, null);
        Joined.Clear();
    }

    /// <summary>Forgets the token. The bot itself stays the host's, in Discord.</summary>
    public static void Disconnect()
    {
        Off();
        Save(s => s.Token = null);
    }

    public static async Task SetAsync(bool anyoneStarts)
    {
        Save(s => s.AnyoneStarts = anyoneStarts);
        if (State == "on") await RegisterAsync();
    }

    // ---------- the line to Discord ----------

    sealed class Session
    {
        public string? Id, Resume;
        public int? Last;
    }

    static async Task RunAsync(string token, CancellationToken ct)
    {
        var session = new Session();
        var wait = Retry;
        while (!ct.IsCancellationRequested)
        {
            var since = DateTime.UtcNow;
            try
            {
                // A line that breaks as soon as it's there isn't tried every few seconds: Discord allows a bot 1000 sign-ins a day.
                if (await ListenAsync(token, session, ct) && DateTime.UtcNow - since > TimeSpan.FromMinutes(1)) wait = Retry;
            }
            catch (Stuck e)
            {
                if (!ct.IsCancellationRequested) (State, Note) = ("stuck", e.Message);
                return;
            }
            catch (Exception)
            {
                // Whatever broke the line, it's tried again: nobody would restart a bot that quietly gave up.
                if (ct.IsCancellationRequested) return;
                Note = "Discord can't be reached right now. HostPilot keeps trying.";
            }
            if (ct.IsCancellationRequested) return;
            if (State == "on") State = "connecting";
            try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, TimeSpan.FromMinutes(5).Ticks));
        }
    }

    sealed class Stuck(string why) : Exception(why);

    /// <summary>One connection, until it ends. True when it got as far as being signed in.</summary>
    static async Task<bool> ListenAsync(string token, Session session, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var signedIn = false;
        try
        {
            await ws.ConnectAsync(new Uri($"{session.Resume ?? Gateway}/?v=10&encoding=json"), over.Token);
            var buffer = new byte[16384];
            Task? beat = null;
            var heard = true;
            while (await ReadAsync(ws, buffer, over.Token) is { } e)
            {
                if ((int?)e["s"] is { } n) session.Last = n;
                switch ((int?)e["op"])
                {
                    case 10: // hello: sign in, or carry on where the last connection broke off
                        var every = (int?)e["d"]?["heartbeat_interval"] ?? 41250;
                        beat = BeatAsync(every);
                        await SendAsync(ws, session is { Id: { } id, Last: { } last }
                            ? new JsonObject { ["op"] = 6, ["d"] = new JsonObject { ["token"] = token, ["session_id"] = id, ["seq"] = last } }
                            : new JsonObject
                            {
                                ["op"] = 2,
                                ["d"] = new JsonObject
                                {
                                    ["token"] = token, ["intents"] = Guilds | (Reads ? Messages | Contents : 0),
                                    ["properties"] = new JsonObject { ["os"] = "windows", ["browser"] = "HostPilot", ["device"] = "HostPilot" },
                                },
                            }, over.Token);
                        break;
                    case 11: heard = true; break;
                    case 1: await SendAsync(ws, new JsonObject { ["op"] = 1, ["d"] = session.Last }, over.Token); break;
                    case 7: return signedIn; // "come back"
                    case 9:
                        if ((bool?)e["d"] != true) (session.Id, session.Last, session.Resume) = (null, null, null);
                        return signedIn;
                    case 0:
                        var (what, d) = ((string?)e["t"], e["d"] as JsonObject ?? []);
                        if (what is "READY" or "RESUMED")
                        {
                            signedIn = true;
                            _socket = ws;
                            if (what == "READY")
                            {
                                (session.Id, session.Resume) = ((string?)d["session_id"], (string?)d["resume_gateway_url"]);
                                Joined.Clear();
                                (Name, AppId) = ((string?)d["user"]?["username"], (string?)d["application"]?["id"]);
                                _ = RegisterAsync(); // not waited for: a slow answer would hold up the heartbeat
                                _shown = null;
                            }
                            (State, Note) = ("on", Reads ? null : "To let Discord messages into the game, turn on Message Content Intent on the bot's page in Discord, then connect again.");
                            _ = PresenceAsync();
                        }
                        else Handle(what, d);
                        break;
                }
            }

            async Task BeatAsync(int every)
            {
                try
                {
                    await Task.Delay((int)(every * Random.Shared.NextDouble()), over.Token);
                    while (true)
                    {
                        if (!heard) { ws.Abort(); return; } // the line is dead without having said so
                        heard = false;
                        await SendAsync(ws, new JsonObject { ["op"] = 1, ["d"] = session.Last }, over.Token);
                        await Task.Delay(every, over.Token);
                    }
                }
                catch (Exception x) when (x is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException) { }
            }

            switch ((int?)ws.CloseStatus)
            {
                case 4004: throw new Stuck("Discord doesn't accept the bot's token any more. Copy a new one: your application, Bot, Reset Token.");
                case 4014 when Reads: // it may not read messages: everything else still works
                    Reads = false;
                    (session.Id, session.Last, session.Resume) = (null, null, null);
                    return true;
                case 4010 or 4011 or 4012 or 4013 or 4014: throw new Stuck($"Discord turned the bot away ({(int)ws.CloseStatus!}).");
                case 4007 or 4009 or 1000 or 1001: (session.Id, session.Last, session.Resume) = (null, null, null); break;
            }
            return signedIn;
        }
        finally
        {
            if (_socket == ws) _socket = null;
            over.Cancel();
            ws.Abort();
        }
    }

    static async Task<JsonObject?> ReadAsync(ClientWebSocket ws, byte[] buffer, CancellationToken ct)
    {
        using var all = new MemoryStream();
        while (true)
        {
            var got = await ws.ReceiveAsync(buffer, ct);
            if (got.MessageType == WebSocketMessageType.Close) return null;
            all.Write(buffer, 0, got.Count);
            if (got.EndOfMessage) return JsonNode.Parse(all.ToArray()) as JsonObject ?? [];
        }
    }

    static async Task SendAsync(ClientWebSocket ws, JsonObject what, CancellationToken ct)
    {
        await SendGate.WaitAsync(ct);
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(what.ToJsonString()), WebSocketMessageType.Text, true, ct); }
        finally { SendGate.Release(); }
    }

    static HttpRequestMessage Request(HttpMethod how, string path, JsonNode? body, string? token)
    {
        var req = new HttpRequestMessage(how, Api + path);
        if (token != null) req.Headers.TryAddWithoutValidation("Authorization", $"Bot {token}");
        req.Headers.TryAddWithoutValidation("User-Agent", "DiscordBot (https://github.com/spyalgol-dot/hostpilot, 1)");
        if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return req;
    }

    /// <summary>Asks Discord, and waits when it says "slower".</summary>
    static async Task<HttpStatusCode> AskAsync(HttpMethod how, string path, JsonNode body, bool signed = true)
    {
        for (var tries = 0; ; tries++)
        {
            using var req = Request(how, path, body, signed ? Settings.Token : null);
            using var res = await Http.Client.SendAsync(req);
            if (res.StatusCode != HttpStatusCode.TooManyRequests || tries >= 3) return res.StatusCode;
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(res.Headers.RetryAfter?.Delta?.TotalSeconds ?? 2, 0.5, 60)));
        }
    }

    // ---------- what the bot's profile says ----------

    static string? _shown;
    static DateTime _shownAt;

    /// <summary>"3 playing on Island" under the bot's name. Asked every 2 seconds, sent only when it changed and not too often.</summary>
    public static async Task PresenceAsync()
    {
        if (_socket is not { } ws || _mgr == null || DateTime.UtcNow - _shownAt < TimeSpan.FromSeconds(15) && _shown != null) return;
        var linked = _mgr.All.Where(s => s.Config.Discord != null).ToList();
        var on = linked.Where(s => s.State == ServerState.Running).ToList();
        var players = on.Sum(s => s.Players.Count);
        var text = linked.Count == 0 ? "" : on.Count == 0 ? "Servers are off" : players > 0 ? $"{players} playing" : on.Count == 1 ? $"{on[0].Config.Name} is on" : $"{on.Count} servers are on";
        if (text == _shown) return;
        (_shown, _shownAt) = (text, DateTime.UtcNow);
        try
        {
            await SendAsync(ws, new JsonObject
            {
                ["op"] = 3,
                ["d"] = new JsonObject
                {
                    ["since"] = null, ["afk"] = false, ["status"] = on.Count > 0 ? "online" : "idle",
                    ["activities"] = text == "" ? [] : new JsonArray(new JsonObject { ["name"] = text, ["state"] = text, ["type"] = 4 }),
                },
            }, default);
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    // ---------- linking ----------

    /// <summary>Links a server to a channel the bot can write in; null unlinks it.</summary>
    public static void Set(ServerInstance s, Link? link)
    {
        if (link != null && link.Channel != s.Config.Discord?.Channel && Where().FirstOrDefault(g => g.Id == link.Guild)?.Channels.Any(c => c.Id == link.Channel) != true)
            throw new InvalidOperationException("The bot isn't in that channel's Discord. Add it there first, then pick the channel.");
        s.UpdateConfig(c => c.Discord = link);
    }

    /// <summary>Says hello in the server's channel, or says why it can't.</summary>
    public static async Task TestAsync(ServerInstance s)
    {
        if (State != "on") throw new InvalidOperationException(Note ?? "The bot isn't connected to Discord yet.");
        if (s.Config.Discord is not { } link) throw new InvalidOperationException("Pick a channel first.");
        var said = await AskAsync(HttpMethod.Post, $"/channels/{link.Channel}/messages", Message($"👋 This channel now follows **{Plain(s.Config.Name)}**. Try /status."));
        if (said is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) throw new InvalidOperationException($"The bot may not write in {ChannelName(link.Channel)}. In Discord, let it see that channel and send messages there.");
        if ((int)said >= 400) throw new InvalidOperationException($"Discord didn't take the message ({(int)said}). Try again in a minute.");
    }

    // ---------- into Discord ----------

    sealed class Outbox
    {
        public readonly List<string> Lines = [];
        public bool Busy;
    }

    static readonly ConcurrentDictionary<string, Outbox> Boxes = new();

    /// <summary>True when the bot tells this server's news, so the webhook needn't.</summary>
    public static bool Takes(ServerInstance s) => State == "on" && s.Config.Discord != null;

    /// <summary>News of a server ("The server is up"), in its channel.</summary>
    public static void Tell(ServerInstance s, string text)
    {
        if (s.Config.Discord is { } link) Post(link.Channel, $"**{Plain(s.Config.Name)}:** {Plain(text)}");
    }

    /// <summary>A line of the game's chat. Whispers and private messages are nobody else's business.</summary>
    public static void Heard(ServerInstance s, ServerInstance.ChatLine line)
    {
        if (s.Config.Discord is not { } link || State != "on" || line.To != null) return;
        var text = line.Kind switch
        {
            "chat" or "bot" when link.Chat => $"**{Plain(line.Name ?? "")}** {Plain(line.Text)}",
            "host" when link.Chat => $"**Host** {Plain(line.Text)}",
            "join" when link.Joins => $"➡️ {Plain(line.Name ?? "")} joined",
            "leave" when link.Joins => $"⬅️ {Plain(line.Name ?? "")} left",
            "death" when link.Joins => $"💀 {Plain(line.Text.Length > 0 ? line.Text : line.Name + " died")}",
            _ => null,
        };
        if (text != null) Post(link.Channel, text);
    }

    /// <summary>Lines that come close together go as one message: Discord takes five a moment per channel, a busy chat makes more.</summary>
    static void Post(string channel, string text)
    {
        var box = Boxes.GetOrAdd(channel, _ => new());
        lock (box)
        {
            if (box.Lines.Count >= 200) box.Lines.RemoveAt(0); // Discord is gone for a while: old chat is no use later
            box.Lines.Add(Cut(text, 1000));
            if (box.Busy) return;
            box.Busy = true;
        }
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(Gather);
                var now = new StringBuilder();
                lock (box)
                {
                    if (box.Lines.Count == 0) { box.Busy = false; return; }
                    while (box.Lines.Count > 0 && now.Length + box.Lines[0].Length < 1990)
                    {
                        if (now.Length > 0) now.Append('\n');
                        now.Append(box.Lines[0]);
                        box.Lines.RemoveAt(0);
                    }
                }
                try
                {
                    var said = await AskAsync(HttpMethod.Post, $"/channels/{channel}/messages", Message(now.ToString()));
                    if (said is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) Note = $"The bot may not write in {ChannelName(channel)}. In Discord, let it see that channel and send messages there.";
                    else if (Note?.StartsWith("The bot may not write") == true) Note = null;
                }
                catch (Exception) { /* these lines are lost, the next ones may get through */ }
            }
        });
    }

    static string ChannelName(string id) => Where().SelectMany(g => g.Channels).FirstOrDefault(c => c.Id == id) is { } c ? $"#{c.Name}" : "its channel";

    /// <summary>A message that pings nobody, whatever a player typed.</summary>
    static JsonObject Message(string text) => new() { ["content"] = text, ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() } };

    [GeneratedRegex(@"([\\*_~`|>#\[\]()<:@-])")]
    private static partial Regex Marks();

    /// <summary>What a player typed, shown as typed: Discord would make bold text, links and headings of it.</summary>
    internal static string Plain(string text) => Marks().Replace(Regex.Replace(text, @"§.|[\r\n]+", " "), @"\$1").Trim();

    // ---------- out of Discord ----------

    static void Handle(string? what, JsonObject d)
    {
        switch (what)
        {
            case "GUILD_CREATE" when (string?)d["id"] is { } id:
                Joined[id] = new JsonObject { ["id"] = id, ["name"] = d["name"]?.DeepClone(), ["channels"] = d["channels"]?.DeepClone() };
                break;
            case "GUILD_UPDATE" when (string?)d["id"] is { } id && Joined.TryGetValue(id, out var g): Joined[id] = new JsonObject { ["id"] = id, ["name"] = d["name"]?.DeepClone(), ["channels"] = g["channels"]?.DeepClone() }; break;
            case "GUILD_DELETE" when (bool?)d["unavailable"] != true && (string?)d["id"] is { } id: Joined.TryRemove(id, out _); break;
            case "CHANNEL_CREATE" or "CHANNEL_UPDATE" or "CHANNEL_DELETE" when (string?)d["guild_id"] is { } id && Joined.TryGetValue(id, out var g):
                // A new list instead of a changed one: Where() may be reading the old.
                var rest = (g["channels"] as JsonArray ?? []).OfType<JsonObject>().Where(c => (string?)c["id"] != (string?)d["id"]).Select(c => (JsonNode)c.DeepClone());
                Joined[id] = new JsonObject { ["id"] = id, ["name"] = g["name"]?.DeepClone(), ["channels"] = new JsonArray([.. what == "CHANNEL_DELETE" ? rest : rest.Append(d.DeepClone())]) };
                break;
            case "MESSAGE_CREATE": _ = Task.Run(() => IntoGameAsync(d)); break;
            case "INTERACTION_CREATE": _ = Task.Run(() => AnswerAsync(d)); break;
        }
    }

    static async Task IntoGameAsync(JsonObject m)
    {
        if ((bool?)m["author"]?["bot"] == true || m["webhook_id"] != null || (int?)m["type"] is not (0 or 19)) return;
        var name = Clean((string?)m["member"]?["nick"] ?? (string?)m["author"]?["global_name"] ?? (string?)m["author"]?["username"] ?? "");
        var text = Readable(m);
        if (name.Length == 0 || text.Length == 0) return;
        foreach (var s in _mgr?.All.Where(s => s.Config.Discord is { Chat: true } l && l.Channel == (string?)m["channel_id"] && s.IsMinecraft && s.State == ServerState.Running) ?? [])
            try { await s.SayFromDiscordAsync(name, text); }
            catch (Exception e) when (e is InvalidOperationException or IOException) { /* it's going down */ }
    }

    /// <summary>A Discord message as one line of game chat: names instead of numbers, and a word for a picture.</summary>
    internal static string Readable(JsonObject m)
    {
        var text = (string?)m["content"] ?? "";
        foreach (var u in m["mentions"]?.AsArray().OfType<JsonObject>() ?? [])
            text = Regex.Replace(text, $"<@!?{(string?)u["id"]}>", "@" + ((string?)u["global_name"] ?? (string?)u["username"] ?? "someone").Replace("$", "$$"));
        text = Regex.Replace(text, "<a?(:\\w+:)\\d+>", "$1");
        text = Regex.Replace(text, @"<#(\d+)>", x => Where().SelectMany(g => g.Channels).FirstOrDefault(c => c.Id == x.Groups[1].Value) is { } c ? $"#{c.Name}" : "#channel");
        text = Regex.Replace(text, @"<@&\d+>", "@role");
        if (m["attachments"] is JsonArray { Count: > 0 } a) text += a.Count == 1 ? " (a file)" : $" ({a.Count} files)";
        text = Clean(text);
        return Cut(text, 256);
    }

    /// <summary>At most this long, never through the middle of an emoji.</summary>
    internal static string Cut(string text, int most) => text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 2]) ? most - 2 : most - 1)] + "…";

    static string Clean(string text) => Regex.Replace(Regex.Replace(text, @"§.?|[\p{Cc}]", " "), @"\s+", " ").Trim();

    // ---------- commands ----------

    static async Task RegisterAsync()
    {
        if (AppId == null) return;
        JsonObject Command(string name, string text, bool managers) => new()
        {
            ["name"] = name, ["description"] = text, ["type"] = 1, ["contexts"] = new JsonArray(0),
            // Who may use it is Discord's own rule, so the owner can still change it per role under Integrations.
            ["default_member_permissions"] = managers ? ManageServer.ToString() : null,
            ["options"] = new JsonArray(new JsonObject { ["name"] = "server", ["description"] = "Which server, when there's more than one here", ["type"] = 3, ["required"] = false, ["autocomplete"] = true }),
        };
        try
        {
            var said = await AskAsync(HttpMethod.Put, $"/applications/{AppId}/commands", new JsonArray(
                Command("status", "Is the server on, and who's playing?", false),
                Command("players", "Who's playing right now?", false),
                Command("start", "Start the server", !Settings.AnyoneStarts),
                Command("stop", "Stop the server", true),
                Command("restart", "Restart the server", true)));
            if ((int)said >= 400) ServerManager.NoteProblem($"Discord didn't take the bot's commands ({(int)said}).");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { ServerManager.NoteProblem($"Discord didn't get the bot's commands: {e.Message}"); }
    }

    static async Task AnswerAsync(JsonObject i)
    {
        try
        {
            var (id, token, type) = ((string?)i["id"], (string?)i["token"], (int?)i["type"]);
            if (id == null || token == null) return;
            Task Reply(int kind, JsonObject data) => AskAsync(HttpMethod.Post, $"/interactions/{id}/{token}/callback", new JsonObject { ["type"] = kind, ["data"] = data }, signed: false);
            Task Private(string text) { var m = Message(text); m["flags"] = 64; return Reply(4, m); }

            // Only servers the host linked in this very Discord: somebody else can add the bot to theirs.
            var here = _mgr?.All.Where(s => s.Config.Discord?.Guild == (string?)i["guild_id"] && i["guild_id"] != null).OrderBy(s => s.Config.Name).ToList() ?? [];
            var data = i["data"] as JsonObject ?? [];
            var asked = (string?)(data["options"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(o => (string?)o["name"] == "server")?["value"];
            if (type == 4)
            {
                await Reply(8, new JsonObject { ["choices"] = new JsonArray([.. here.Where(s => s.Config.Name.Contains(asked ?? "", StringComparison.OrdinalIgnoreCase)).Take(25)
                    .Select(s => new JsonObject { ["name"] = Cut(s.Config.Name, 100), ["value"] = s.Id })]) });
                return;
            }
            var who = Clean((string?)i["member"]?["nick"] ?? (string?)i["member"]?["user"]?["global_name"] ?? (string?)i["member"]?["user"]?["username"] ?? "Someone");
            var me = (string?)i["member"]?["user"]?["id"];
            if (type == 3) // the "Stop anyway" button: only for the one who asked, on a message only they see
            {
                if (((string?)data["custom_id"])?.Split(':') is ["stop" or "restart", var sid, var asker] parts && asker == me && here.FirstOrDefault(s => s.Id == sid) is { } sure)
                    await Reply(7, Act(sure, parts[0], who));
                return;
            }
            if (type != 2) return;
            if (here.Count == 0) { await Private("No server is linked here yet. The host picks a channel in HostPilot, under the server's Settings."); return; }
            var s = asked != null ? here.FirstOrDefault(s => s.Id == asked || s.Config.Name.Equals(asked, StringComparison.OrdinalIgnoreCase))
                : here.FirstOrDefault(s => s.Config.Discord!.Channel == (string?)i["channel_id"]) ?? (here.Count == 1 ? here[0] : null);
            if (s == null) { await Private($"Which server? Add its name: {string.Join(", ", here.Select(s => Plain(s.Config.Name)))}"); return; }
            switch ((string?)data["name"])
            {
                case "status": await Reply(4, await StatusAsync(s)); break;
                case "players":
                    await Reply(4, Message(s.State != ServerState.Running ? $"**{Plain(s.Config.Name)}** is off."
                        : !s.IsMinecraft ? $"HostPilot can't see who plays {s.Game.Name}."
                        : s.Players.Count == 0 ? $"Nobody is on **{Plain(s.Config.Name)}** right now."
                        : $"**{s.Players.Count} on {Plain(s.Config.Name)}:** {string.Join(", ", s.Players.Take(100).Select(Plain))}"));
                    break;
                case "stop" or "restart" when s.State == ServerState.Running && s.Players.Count > 0:
                    var verb = (string)data["name"]!;
                    var sure = Message($"{(s.Players.Count == 1 ? "1 player is" : $"{s.Players.Count} players are")} on **{Plain(s.Config.Name)}**. {(verb == "stop" ? "Stop" : "Restart")} it anyway?");
                    sure["flags"] = 64;
                    sure["components"] = new JsonArray(new JsonObject { ["type"] = 1, ["components"] = new JsonArray(new JsonObject { ["type"] = 2, ["style"] = 4, ["label"] = verb == "stop" ? "Stop anyway" : "Restart anyway", ["custom_id"] = $"{verb}:{s.Id}:{me}" }) });
                    await Reply(4, sure);
                    break;
                case "start" or "stop" or "restart": await Reply(4, Act(s, (string)data["name"]!, who)); break;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or FormatException or IOException) { }
    }

    /// <summary>Sets it going and answers at once: Discord waits three seconds, a server takes longer. "It's up" follows as news.</summary>
    static JsonObject Act(ServerInstance s, string what, string who)
    {
        var name = $"**{Plain(s.Config.Name)}**";
        var on = s.IsRunning || s.State is ServerState.Starting or ServerState.Running;
        string? no = s.Work is { } work ? $"HostPilot is still {work} on {name}. Try again when that's done."
            : s.State == ServerState.Stopping ? $"{name} is just stopping."
            : what == "start" && on ? $"{name} is already {(s.State == ServerState.Starting ? "starting" : "on")}."
            : what == "stop" && !on && !s.Asleep ? $"{name} is already off." : null;
        JsonObject answer;
        if (no != null) answer = Message(no);
        else
        {
            s.AppendLog([$"[HostPilot] {who} asked for a {what} in Discord."]);
            _ = Task.Run(async () =>
            {
                try
                {
                    await (what switch { "start" => s.StartAsync(), "stop" => s.StopAsync(), _ when on => s.RestartAsync(), _ => s.StartAsync() });
                    if (what != "stop" && s.State is ServerState.Stopped or ServerState.Crashed && s.Error is { } why) Tell(s, $"It didn't start. {why}");
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException or System.ComponentModel.Win32Exception) { Tell(s, $"That didn't work. {e.Message}"); }
            });
            answer = Message(what switch { "start" => $"Starting {name}. You'll read here when it's up.", "stop" => $"Stopping {name}.", _ => $"Restarting {name}. You'll read here when it's back." });
        }
        answer["components"] = new JsonArray(); // takes the button away again
        return answer;
    }

    static async Task<JsonObject> StatusAsync(ServerInstance s)
    {
        var running = s.State == ServerState.Running;
        var fields = new JsonArray();
        void Field(string name, string text) => fields.Add(new JsonObject { ["name"] = name, ["value"] = Cut(text, 1000), ["inline"] = true });
        if (running && s.IsMinecraft) Field("Players", s.Players.Count == 0 ? "Nobody right now" : $"{s.Players.Count}: {string.Join(", ", s.Players.Take(30).Select(Plain))}");
        Field(s.IsMinecraft ? "Minecraft" : "Game", s.IsMinecraft ? $"{s.Config.McVersion} {ServerTypes.Find(s.Config.Loader)?.Name}".Trim() : s.Game.Name);
        if (s.Config.Discord!.Address && await Connections.AddressAsync(s) is { } address) Field("Address", $"`{address.Replace("`", "")}`");
        var message = Message("");
        message["embeds"] = new JsonArray(new JsonObject
        {
            ["title"] = Cut(s.Config.Name, 200), ["color"] = running ? 0x3FB950 : s.State == ServerState.Starting ? 0xD29922 : 0x8B949E, ["fields"] = fields,
            ["description"] = running ? "It's on." : s.State switch { ServerState.Starting => "It's starting.", ServerState.Stopping => "It's stopping.", ServerState.Crashed => "It crashed.", _ => s.Asleep ? "It's asleep, and wakes up when someone joins." : "It's off." },
        });
        return message;
    }
}

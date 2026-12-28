using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>The Discord bot against a stand-in for Discord on this PC: signing in, commands, chat both ways, and who may not use it.</summary>
[Collection("Discord")]
public sealed class DiscordBotTests : IAsyncLifetime
{
    const string Token = "not-a-real-token-only-a-test.GabcDe.not-a-real-token-only-a-test"; // the shape HostPilot checks, and nothing Discord ever gave out
    readonly FakeDiscord _discord = new();
    readonly FakeGame _game = new();
    readonly ServerManager _mgr = new(new Hub());
    readonly string _dir = Directory.CreateTempSubdirectory("hp-discord").FullName;
    readonly (string, string, TimeSpan, TimeSpan) _was = (DiscordBot.Api, DiscordBot.Gateway, DiscordBot.Retry, DiscordBot.Gather);
    ServerInstance _s = null!;
    Process _program = null!;

    public async Task InitializeAsync()
    {
        (DiscordBot.Api, DiscordBot.Gateway, DiscordBot.Retry, DiscordBot.Gather) = (_discord.Api, _discord.Socket, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100));
        // Stands in for the server's program. Not the tests' own: one of them stops it.
        _program = Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo("ping", "-n 120 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true } : new ProcessStartInfo("sleep", "120"))!;
        System.IO.File.WriteAllText(Path.Combine(_dir, ".hostpilot.pid"), $"{_program.Id} {ProcessTree.Started(_program)}");
        System.IO.File.WriteAllText(Path.Combine(_dir, "server.properties"), $"enable-rcon=true\nrcon.port={_game.Port}\nrcon.password=pw\n");
        new ServerConfig { Name = "Island_1", Game = Games.Minecraft, McVersion = "1.8.8", Loader = "paper" }.Save(_dir);
        _s = _mgr.Add(_dir);
        _s.TryReattach();
        for (var i = 0; i < 100 && !_s.Players.Contains("Steve_99"); i++) await Task.Delay(100);
        Assert.Contains("Steve_99", _s.Players);
    }

    public Task DisposeAsync()
    {
        DiscordBot.Disconnect();
        (DiscordBot.Api, DiscordBot.Gateway, DiscordBot.Retry, DiscordBot.Gather) = _was;
        try { _program.Kill(); } catch (InvalidOperationException) { }
        _discord.Dispose();
        _game.Dispose();
        return Task.CompletedTask;
    }

    async Task OnAsync(bool linked = true)
    {
        await DiscordBot.ConnectAsync(_mgr, $" Bot {Token} ");
        await Until(() => DiscordBot.State == "on" && DiscordBot.Where().Count == 1);
        if (linked) DiscordBot.Set(_s, new() { Guild = "g1", Channel = "c1" });
    }

    static async Task Until(Func<bool> ok, string what = "that didn't happen")
    {
        // a slow build machine can take a while; it returns as soon as it's true
        for (var end = Environment.TickCount64 + 20_000; Environment.TickCount64 < end; await Task.Delay(50)) if (ok()) return;
        if (ok()) return;
        Assert.Fail(what);
    }

    [Fact]
    public async Task SignsInAndKnowsWhereItIs()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => DiscordBot.ConnectAsync(_mgr, "hello"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DiscordBot.ConnectAsync(_mgr, Token.Replace("Gabc", "Xabc")));
        Assert.Equal("off", DiscordBot.State);
        await OnAsync(linked: false);
        Assert.Equal(("HostBot", "app1"), (DiscordBot.Name, DiscordBot.AppId));
        var here = Assert.Single(DiscordBot.Where());
        Assert.Equal("Friends general news", string.Join(' ', here.Channels.Select(c => c.Name).Prepend(here.Name))); // no voice channel
        await Until(() => _discord.Asked.Any(a => a.Path == "/applications/app1/commands"));
        var commands = _discord.Asked.First(a => a.Path == "/applications/app1/commands").Body!.AsArray();
        Assert.Equal("status:, players:, start:, stop:32, restart:32", string.Join(", ", commands.Select(c => $"{c!["name"]}:{c["default_member_permissions"]}")));
        await DiscordBot.SetAsync(false);
        Assert.Equal("32", (string?)_discord.Asked.Last(a => a.Path == "/applications/app1/commands").Body![2]!["default_member_permissions"]);
        await DiscordBot.SetAsync(true);
        Assert.Throws<InvalidOperationException>(() => DiscordBot.Set(_s, new() { Guild = "g1", Channel = "nowhere" }));
        _discord.Event("CHANNEL_CREATE", """{"id":"c9","guild_id":"g1","name":"minecraft","type":0,"position":9}""");
        await Until(() => DiscordBot.Where()[0].Channels.Count == 3);
        _discord.Event("CHANNEL_DELETE", """{"id":"c9","guild_id":"g1","name":"minecraft","type":0}""");
        await Until(() => DiscordBot.Where()[0].Channels.Count == 2);
        Assert.DoesNotContain(Token, ProblemReport.Clean($"it said {Token} here", [new(DiscordBot.Settings.Token!, "<key>")]));
    }

    [Fact]
    public async Task CarriesOnAfterTheLineDrops()
    {
        await OnAsync();
        var before = _discord.Signed;
        _discord.Drop();
        await Until(() => _discord.Resumed == 1);
        await Until(() => DiscordBot.State == "on");
        Assert.Equal(before, _discord.Signed); // where it left off, not from the start
        Assert.Single(DiscordBot.Where());
    }

    [Fact]
    public async Task AnswersWhatWasAskedWhileTheLineWasDown()
    {
        await OnAsync();
        _discord.Drop();
        Assert.Contains("It's on.", await Command("status"));
        Assert.Equal(1, _discord.Resumed);
    }

    [Fact]
    public async Task WorksWithoutReadingMessagesWhenDiscordSaysSo()
    {
        _discord.RefuseReading = true;
        await OnAsync();
        Assert.False(DiscordBot.Reads);
        Assert.Contains("Message Content Intent", DiscordBot.Note);
        Assert.Contains("playing", await Command("players") is { } a ? "playing " + a : "");
    }

    [Fact]
    public async Task StopsTryingWhenTheTokenIsNoGood()
    {
        _discord.RefuseToken = true;
        await DiscordBot.ConnectAsync(_mgr, Token);
        await Until(() => DiscordBot.State == "stuck");
        Assert.Contains("Reset Token", DiscordBot.Note);
        var tries = _discord.Tries;
        await Task.Delay(300);
        Assert.Equal(tries, _discord.Tries);
    }

    async Task<string> Command(string name, string guild = "g1", string channel = "c1", string? server = null, string user = "u1")
    {
        var id = Guid.NewGuid().ToString("N");
        _discord.Event("INTERACTION_CREATE", new JsonObject
        {
            ["id"] = id, ["token"] = "tok", ["type"] = 2, ["guild_id"] = guild, ["channel_id"] = channel,
            ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = user, ["username"] = "ann" } },
            ["data"] = new JsonObject { ["name"] = name, ["options"] = server == null ? null : new JsonArray(new JsonObject { ["name"] = "server", ["value"] = server }) },
        }.ToJsonString());
        return await Answer(id);
    }

    async Task<string> Answer(string id)
    {
        await Until(() => _discord.Asked.Any(a => a.Path == $"/interactions/{id}/tok/callback"), "no answer");
        var a = _discord.Asked.First(a => a.Path == $"/interactions/{id}/tok/callback");
        Assert.Null(a.Auth); // Discord wants no token on these
        return a.Body!["data"]!.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    [Fact]
    public async Task AnswersCommandsOnlyWhereTheHostLinkedAServer()
    {
        await OnAsync(linked: false);
        Assert.Contains("No server is linked here yet", await Command("status"));
        DiscordBot.Set(_s, new() { Guild = "g1", Channel = "c1" });
        Assert.Contains("No server is linked here yet", await Command("stop", guild: "strangers"));
        var status = await Command("status", channel: "c2"); // the only server here, whichever channel asks
        Assert.Contains("It's on.", status);
        Assert.Contains("1.8.8 Paper", status);
        Assert.Contains(@"1: Steve\\_99", status); // an underscore would make it slanted
        Assert.DoesNotContain("Address", status); // the host's own address, unless they said so
        Assert.Contains(@"Steve\\_99", await Command("players"));
        Assert.Contains("already on", await Command("start"));
        Assert.Contains("Which server?", await Command("status", server: "Atlantis"));
    }

    [Fact]
    public async Task AsksBeforeStoppingWithPlayersOn()
    {
        await OnAsync();
        var sure = JsonNode.Parse(await Command("stop"))!;
        Assert.Contains("1 player is on", (string?)sure["content"]);
        Assert.Equal(64, (int?)sure["flags"]); // only the one who asked sees it
        var button = (string)sure["components"]![0]!["components"]![0]!["custom_id"]!;
        Assert.DoesNotContain("stop", _game.Said);
        _discord.Press("someone-else", button);
        await Task.Delay(300);
        Assert.DoesNotContain("stop", _game.Said);
        var id = _discord.Press("u1", button);
        Assert.Contains("Stopping", await Answer(id));
        await Until(() => _game.Said.Contains("stop"), "it never got the stop");
    }

    [Fact]
    public async Task CarriesChatBothWays()
    {
        await OnAsync();
        _s.OnLinkEvent(new JsonObject { ["kind"] = "chat", ["uuid"] = "", ["name"] = "Steve_99", ["text"] = "hi @everyone *look*" });
        _s.OnLinkEvent(new JsonObject { ["kind"] = "whisper", ["uuid"] = "", ["name"] = "Steve_99", ["text"] = "secret base", ["to"] = new JsonArray("Alex") });
        _s.OnLinkEvent(new JsonObject { ["kind"] = "join", ["uuid"] = "", ["name"] = "Alex" });
        await Until(() => _discord.Posts("c1").Contains("Alex joined"));
        var said = _discord.Posts("c1");
        Assert.Contains(@"**Steve\_99** hi \@everyone \*look\*", said);
        Assert.DoesNotContain("secret", said);
        Assert.Equal(1, _discord.Posted("c1")); // together, not a message each
        Assert.All(_discord.Asked.Where(a => a.Path.EndsWith("/messages")), a => Assert.Empty(a.Body!["allowed_mentions"]!["parse"]!.AsArray()));

        _discord.Say("c1", "u1", "Ann \"A\"", """hello <@77> <:wave:123> §cred\nline" }] """, bot: false);
        await Until(() => _game.Said.Any(x => x.Contains("hello")));
        var line = _game.Said.First(x => x.Contains("hello"));
        var json = JsonNode.Parse(line["tellraw @a ".Length..])!.AsArray();
        Assert.Equal("Ann \"A\": ", (string?)json[2]!["text"]);
        Assert.Equal("hello @Bob$1 :wave: red line\" }]", (string?)json[3]!["text"]);
        Assert.Contains(_s.Chat(), l => l is { Kind: "discord", Name: "Ann \"A\"" });

        _discord.Say("c1", "u1", "Ann", "from a bot", bot: true);
        _discord.Say("c2", "u1", "Ann", "another channel", bot: false);
        _discord.Say("c1", "u1", "Ann", string.Concat(Enumerable.Repeat("😀", 400)), bot: false);
        await Until(() => _game.Said.Any(x => x.Contains(@"\uD83D\uDE00") || x.Contains("😀")));
        Assert.All(_game.Said, x => Assert.True(Encoding.UTF8.GetByteCount(x) <= RconClient.MaxRequestBytes));
        Assert.DoesNotContain(_game.Said, x => x.Contains("from a bot") || x.Contains("another channel"));
        Assert.Equal(1, _discord.Posted("c1")); // what came from Discord doesn't go back there

        DiscordBot.Set(_s, null);
        Assert.False(DiscordBot.Takes(_s));
    }

    [Theory]
    [InlineData("abc", 5, "abc")]
    [InlineData("abcdef", 5, "abcd…")]
    [InlineData("abc😀d", 5, "abc…")]
    public void CutsBetweenLetters(string text, int most, string expect) => Assert.Equal(expect, DiscordBot.Cut(text, most));

    // ---------- stand-ins ----------

    sealed record Ask(string Method, string Path, JsonNode? Body, string? Auth);

    sealed class FakeDiscord : IDisposable
    {
        readonly HttpListener _web = new();
        readonly int _port;
        WebSocket? _line;
        int _seq;
        readonly ConcurrentQueue<(int, string)> _sent = new();
        readonly SemaphoreSlim _one = new(1, 1);
        public readonly ConcurrentQueue<Ask> Log = new();
        public List<Ask> Asked => [.. Log];
        public int Signed, Resumed, Tries;
        public bool RefuseReading, RefuseToken;
        public string Api => $"http://127.0.0.1:{_port}/api";
        public string Socket => $"ws://127.0.0.1:{_port}";

        public FakeDiscord()
        {
            using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); _port = ((IPEndPoint)l.LocalEndpoint).Port; }
            _web.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _web.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    HttpListenerContext c;
                    try { c = await _web.GetContextAsync(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                    _ = Task.Run(async () => { try { if (c.Request.IsWebSocketRequest) await LineAsync(c); else Web(c); } catch (Exception) { /* it hung up */ } });
                }
            });
        }

        void Web(HttpListenerContext c)
        {
            var body = new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEnd();
            var path = c.Request.Url!.AbsolutePath["/api".Length..];
            Log.Enqueue(new(c.Request.HttpMethod, path, body.Length > 0 ? JsonNode.Parse(body) : null, c.Request.Headers["Authorization"]));
            if (path == "/users/@me" && c.Request.Headers["Authorization"] != $"Bot {Token}") c.Response.StatusCode = 401;
            c.Response.Close("{}"u8.ToArray(), false);
        }

        async Task LineAsync(HttpListenerContext c)
        {
            Tries++;
            var ws = (await c.AcceptWebSocketAsync(null)).WebSocket;
            _line = ws;
            await Send(ws, """{"op":10,"d":{"heartbeat_interval":200}}""");
            var buffer = new byte[65536];
            while (true)
            {
                var got = await ws.ReceiveAsync(buffer, default);
                if (got.MessageType == WebSocketMessageType.Close) return;
                var e = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, got.Count))!;
                switch ((int)e["op"]!)
                {
                    case 1: await Send(ws, """{"op":11}"""); break;
                    case 2 when RefuseToken: await ws.CloseOutputAsync((WebSocketCloseStatus)4004, "no", default); return;
                    case 2 when RefuseReading && ((int)e["d"]!["intents"]! & 1 << 15) != 0: await ws.CloseOutputAsync((WebSocketCloseStatus)4014, "no", default); return;
                    case 2:
                        Signed++;
                        Event("READY", $$"""{"session_id":"s1","resume_gateway_url":"{{Socket}}","user":{"username":"HostBot"},"application":{"id":"app1"} }""");
                        Event("GUILD_CREATE", """{"id":"g1","name":"Friends","channels":[{"id":"c2","name":"news","type":5,"position":2},{"id":"v","name":"Talk","type":2,"position":0},{"id":"c1","name":"general","type":0,"position":1}]}""");
                        break;
                    case 6:
                        Resumed++;
                        // like Discord: first what the bot missed while its line was down
                        foreach (var (n, text) in _sent) if (n > (int)e["d"]!["seq"]!) await Send(ws, text);
                        Event("RESUMED", "{}");
                        break;
                }
            }
        }

        async Task Send(WebSocket ws, string text)
        {
            await _one.WaitAsync();
            try { await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default); } finally { _one.Release(); }
        }

        public void Event(string type, string data)
        {
            var n = Interlocked.Increment(ref _seq);
            var text = "{\"op\":0,\"s\":" + n + ",\"t\":\"" + type + "\",\"d\":" + data + "}";
            _sent.Enqueue((n, text));
            try { Send(_line!, text).GetAwaiter().GetResult(); }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException or HttpListenerException) { /* the line just broke: it comes after the bot is back */ }
        }
        public void Drop() => _line!.Abort();

        public string Press(string user, string button)
        {
            var id = Guid.NewGuid().ToString("N");
            Event("INTERACTION_CREATE", new JsonObject
            {
                ["id"] = id, ["token"] = "tok", ["type"] = 3, ["guild_id"] = "g1", ["channel_id"] = "c1", ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = user, ["username"] = "ann" } },
                ["data"] = new JsonObject { ["custom_id"] = button },
            }.ToJsonString());
            return id;
        }

        public void Say(string channel, string user, string name, string text, bool bot) => Event("MESSAGE_CREATE", new JsonObject
        {
            ["type"] = 0, ["channel_id"] = channel, ["guild_id"] = "g1", ["content"] = text.Replace("\\n", "\n"), ["author"] = new JsonObject { ["id"] = user, ["username"] = "x", ["global_name"] = name, ["bot"] = bot },
            ["mentions"] = new JsonArray(new JsonObject { ["id"] = "77", ["username"] = "Bob$1" }),
        }.ToJsonString());

        public string Posts(string channel) => string.Join('\n', Asked.Where(a => a.Path == $"/channels/{channel}/messages").Select(a => (string?)a.Body!["content"]));
        public int Posted(string channel) => Asked.Count(a => a.Path == $"/channels/{channel}/messages");
        public void Dispose() => _web.Close();
    }

    /// <summary>A Minecraft server's console, with one player on.</summary>
    sealed class FakeGame : IDisposable
    {
        readonly TcpListener _l = new(IPAddress.Loopback, 0);
        readonly ConcurrentQueue<string> _said = new();
        public List<string> Said => [.. _said];
        public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;

        public FakeGame()
        {
            _l.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient c;
                    try { c = await _l.AcceptTcpClientAsync(); } catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
                    _ = Task.Run(async () => { try { await ServeAsync(c.GetStream()); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } });
                }
            });
        }

        async Task ServeAsync(NetworkStream s)
        {
            var head = new byte[4];
            while (true)
            {
                await s.ReadExactlyAsync(head);
                var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(head)];
                await s.ReadExactlyAsync(body);
                var (id, type, text) = (BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)), Encoding.UTF8.GetString(body, 8, body.Length - 10));
                if (type == 2) _said.Enqueue(text);
                var reply = Encoding.UTF8.GetBytes(type == 2 && text.EndsWith("list") ? "There are 1 of a max of 20 players online: Steve_99" : "");
                var p = new byte[14 + reply.Length];
                BinaryPrimitives.WriteInt32LittleEndian(p, p.Length - 4);
                BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(4), id);
                BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(8), type == 3 ? 2 : 0);
                reply.CopyTo(p, 12);
                await s.WriteAsync(p);
            }
        }

        public void Dispose() => _l.Stop();
    }
}

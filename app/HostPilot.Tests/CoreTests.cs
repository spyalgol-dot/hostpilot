using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

public class NetworkAndSkinTests
{
    const string Netcheck = "Report:\n\t* Time: 2026-10-28 13:00:40\n\t* UDP: true\n\t* IPv4: yes, 1.2.3.4:26002\n\t* MappingVariesByDestIP: true\n" +
        "\t* PortMapping: UPnP\n\t* CaptivePortal: false\n\t* Nearest DERP: Johannesburg\n\t* DERP latency:\n\t\t- jnb: 22.5ms  (Johannesburg)\n\t\t- nai: 87.3ms  (Nairobi)\n";

    [Fact]
    public void ReadsNetcheck() // the real report from the host PC, 2026-10-28
    {
        var c = Tailscale.ParseCheck(Netcheck);
        Assert.True(c.Udp && c.HardNat && c.Good);
        Assert.Equal("UPnP", c.PortMapping);
        Assert.Equal("Johannesburg", c.NearestRelay);
        Assert.Equal(22.5, c.RelayMs);
        var noUpnp = Tailscale.ParseCheck(Netcheck.Replace("\t* PortMapping: UPnP\n", "\t* PortMapping: \n"));
        Assert.False(noUpnp.Good);
        Assert.Contains("UPnP", noUpnp.Verdict);
        Assert.False(Tailscale.ParseCheck(Netcheck.Replace("UDP: true", "UDP: false")).Good);
    }

    [Fact]
    public void SpotsCarrierGradeNat() // the host PC's router reported 100.73.82.98 while the internet saw 1.2.3.4
    {
        var c = Tailscale.ParseCheck(Netcheck);
        Assert.Equal("1.2.3.4", c.PublicIp);
        var shared = Tailscale.Judge(c, "100.73.82.98");
        Assert.True(shared.SharedAddress);
        Assert.False(shared.Good);
        Assert.Contains("internet provider", shared.Verdict);
        Assert.True(Tailscale.Judge(c, "5.6.7.8").SharedAddress); // router's address isn't the one the internet sees: double NAT
        var own = Tailscale.Judge(c, "1.2.3.4");
        Assert.False(own.SharedAddress);
        Assert.Equal(c.Verdict, own.Verdict);
        Assert.Same(c, Tailscale.Judge(c, null)); // no UPnP router: no opinion
        foreach (var ip in new[] { "100.64.0.1", "100.127.255.254", "10.1.2.3", "172.16.0.1", "192.168.1.254" })
            Assert.True(Tailscale.IsSharedOrPrivate(System.Net.IPAddress.Parse(ip)), ip);
        foreach (var ip in new[] { "100.128.0.1", "100.63.0.1", "172.32.0.1", "165.165.122.164" })
            Assert.False(Tailscale.IsSharedOrPrivate(System.Net.IPAddress.Parse(ip)), ip);
    }

    [Fact]
    public void SkinConfigKeepsTheModsOwnSettings()
    {
        var existing = """{"version":3,"language":"de_de","join":{"refreshSkin":false,"autoFetch":{"enabled":false,"providers":["mojang"]}},"providers":{"mineskin":{"apiKey":"old","name":"web"},"custom":[{"name":"mine","type":"yggdrasil"},{"name":"tlauncher","type":"username-url","urlTemplate":"x"}]}}""";
        var c = new ServerConfig { Skins = true, SkinsFirst = "tlauncher", MineskinKey = " key " };
        var j = Skins.Configure(existing, c, 8765);
        Assert.Equal("de_de", (string?)j["language"]);
        Assert.False((bool)j["join"]!["refreshSkin"]!);
        Assert.True((bool)j["join"]!["autoFetch"]!["enabled"]!);
        Assert.Equal("""["tlauncher","mojang"]""", j["join"]!["autoFetch"]!["providers"]!.ToJsonString());
        Assert.Equal("key", (string?)j["providers"]!["mineskin"]!["apiKey"]);
        var custom = j["providers"]!["custom"]!.AsArray();
        Assert.Equal(2, custom.Count); // the user's own provider stays, ours is replaced, not duplicated
        Assert.Equal("http://127.0.0.1:8765/skins/tlauncher/{username}", (string?)custom[1]!["urlTemplate"]);
        // No MineSkin key: TLauncher pictures can't be signed, so only official skins are looked up.
        Assert.Equal("""["mojang"]""", Skins.Configure(null, new ServerConfig { Skins = true }, 8765)["join"]!["autoFetch"]!["providers"]!.ToJsonString());
        Assert.Equal(3, (int)Skins.Configure(null, c, 8765)["version"]!);
    }
}

[Collection("Ollama")]
public class ScriptTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hp-scripts-" + Guid.NewGuid().ToString("N"));
    readonly ServerInstance _server;

    public ScriptTests()
    {
        Directory.CreateDirectory(_dir);
        _server = new ServerInstance(_dir, new Hub());
    }

    public void Dispose()
    {
        _server.Scripts.Dispose();
        Directory.Delete(_dir, true);
    }

    void Write(string file, string code)
    {
        Directory.CreateDirectory(_server.Scripts.Dir);
        File.WriteAllText(Path.Combine(_server.Scripts.Dir, file), code);
        _server.Scripts.Reload(file);
    }

    /// <summary>Script calls run on the thread pool; wait for their effect.</summary>
    static void Eventually(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new Xunit.Sdk.XunitException($"Timed out waiting for: {what}");
            Thread.Sleep(20);
        }
    }

    dynamic Describe(string file) => _server.Scripts.Describe(file);
    string[] Errors(string file) => ((dynamic)_server.Scripts.Describe(file)).errors;

    [Fact]
    public void EventsCommandsAndStoreWork()
    {
        Write("t.js", """
            on('join', player => store.set('joined', { name: player.name, owner: player.isOwner }));
            on('chat', (player, message) => store.set('said', message.toUpperCase()));
            on('death', (player, killer, message, mob) => store.set('death', [player.name, killer, message, mob]));
            command('home', (player, args) => store.set('home', args.length + ':' + args[0]), { help: 'go home' });
            every(5, 'minutes', () => {});
            """);
        var d = Describe("t.js");
        Assert.True((bool)d.running);
        Assert.Equal(new[] { "chat", "death", "join" }, (string[])d.events);
        Assert.Equal(new[] { "!home" }, (string[])d.commands);
        Assert.Equal(1, (int)d.timers);
        Assert.Contains("home", _server.Scripts.Aliases());
        Assert.Contains("help", _server.Scripts.Aliases()); // built-ins too

        _server.Scripts.FirePlayer("join", "Steve");
        Eventually(() => _server.Scripts.Store()["joined"] != null, "join handler");
        Assert.Equal("Steve", (string?)_server.Scripts.Store()["joined"]!["name"]);
        Assert.False((bool)_server.Scripts.Store()["joined"]!["owner"]!);

        _server.Scripts.FirePlayer("chat", "Steve", "hello there");
        Eventually(() => _server.Scripts.Store()["said"] != null, "chat handler");
        Assert.Equal("HELLO THERE", (string?)_server.Scripts.Store()["said"]);

        _server.Scripts.Fire("death", r => [r.Wrap(_server.Scripts.Player("Steve")), r.Wrap(null), r.Wrap("Steve fell"), r.Wrap("Zombie")]);
        Eventually(() => _server.Scripts.Store()["death"] != null, "death handler");
        Assert.Equal("""["Steve",null,"Steve fell","Zombie"]""", _server.Scripts.Store()["death"]!.ToJsonString());

        _server.Scripts.Alias("Steve", "!HOME base two");
        Eventually(() => _server.Scripts.Store()["home"] != null, "!home command");
        Assert.Equal("2:base", (string?)_server.Scripts.Store()["home"]);
        Assert.Empty(Errors("t.js"));

        // store.json survives: a new host reads it back.
        Eventually(() => File.Exists(Path.Combine(_server.Scripts.Dir, "store.json")), "store saved");
        Assert.Contains("HELLO THERE", File.ReadAllText(Path.Combine(_server.Scripts.Dir, "store.json")));
    }

    [Fact]
    public void BrokenScriptsAreReportedNotFatal()
    {
        Write("syntax.js", "on('join', player => {");
        Assert.Contains("SyntaxError", Errors("syntax.js")[0]);

        Write("unknown.js", "on('jump', () => {});");
        Assert.Contains("Unknown event", Errors("unknown.js")[0]);

        Write("loop.js", "on('ready', () => { while (true) {} });");
        _server.Scripts.Fire("ready", _ => []);
        Eventually(() => Errors("loop.js").Length > 0, "endless loop stopped");
        Assert.Contains("stopped", Errors("loop.js")[0]);

        // No sandbox escape: there is no CLR, require or file access.
        Write("escape.js", "store.set('t', typeof System + typeof require + typeof importNamespace);");
        Eventually(() => _server.Scripts.Store()["t"] != null, "escape probe");
        Assert.Equal("undefinedundefinedundefined", (string?)_server.Scripts.Store()["t"]);

        // Switched off: no handlers run, and its !command goes away.
        Write("cmd.js", "command('fly', p => {});"); // no options object: must still work
        Assert.Contains("fly", _server.Scripts.Aliases());
        Write("bad-timer.js", "every(5, 'minutes');");
        Assert.Contains("must be a function", Errors("bad-timer.js")[0]);
        _server.UpdateConfig(c => c.DisabledScripts.Add("cmd.js"));
        _server.Scripts.Reload("cmd.js");
        Assert.DoesNotContain("fly", _server.Scripts.Aliases());
        Assert.False((bool)Describe("cmd.js").running);
    }

    [Fact]
    public void WhispersCommandsAndChatGoToTheRightPlaces()
    {
        Write("w.js", "on('whisper', (p, to, msg) => store.set('w', p.name + '>' + to + ':' + msg));");
        JsonObject Ev(string json) => (JsonObject)JsonNode.Parse(json)!;
        _server.OnLinkEvent(Ev("""{"kind":"whisper","name":"Alex","to":["Bob","Cy"],"text":"secret plan"}"""));
        _server.OnLinkEvent(Ev("""{"kind":"chat","name":"Alex","text":"hello all"}"""));
        _server.OnLinkEvent(Ev("""{"kind":"command","name":"Alex","text":"give @s diamond 64"}"""));
        _server.OnLinkEvent(Ev("""{"kind":"command","name":"Alex","text":"msg Bob secret plan"}""")); // shown as the whisper, not twice
        _server.OnLinkEvent(Ev("""{"kind":"alias","name":"Alex","text":"!help"}"""));               // a command, never chat

        var chat = _server.Chat();
        Assert.Equal(["whisper", "chat"], chat.Select(c => c.Kind));
        Assert.Equal("Bob, Cy", chat[0].To);
        Assert.Equal("secret plan", chat[0].Text);
        Assert.Equal(["give @s diamond 64"], _server.Commands().Select(c => c.Text));
        Eventually(() => _server.Scripts.Store()["w"] != null, "whisper event");
        Assert.Equal("Alex>Bob, Cy:secret plan", (string?)_server.Scripts.Store()["w"]);

        // History survives HostPilot restarting (and updating): a fresh instance reads it back, a torn line is skipped.
        File.AppendAllText(Path.Combine(_dir, ".hostpilot", "chat.jsonl"), "{\"time\":\"2026-10-28T1");
        var reopened = new ServerInstance(_dir, new Hub());
        Assert.Equal(["whisper", "chat"], reopened.Chat().Select(c => c.Kind));
        Assert.Equal("secret plan", reopened.Chat()[0].Text);
        Assert.Equal(["give @s diamond 64"], reopened.Commands().Select(c => c.Text));
        reopened.Scripts.Dispose();
    }

    /// <summary>A one-shot fake Ollama: answers the next HTTP request with this status and body, and keeps what it was sent.</summary>
    static (string url, Task<string> request) FakeOllama(int status, string body)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var url = $"http://127.0.0.1:{((System.Net.IPEndPoint)l.LocalEndpoint).Port}";
        var request = Task.Run(async () =>
        {
            using var c = await l.AcceptTcpClientAsync();
            var s = c.GetStream();
            var buf = new byte[65536];
            var got = new StringBuilder();
            while (!got.ToString().Contains("\r\n\r\n") || got.ToString().Split("\r\n\r\n", 2)[1].Length < ContentLength(got.ToString()))
                got.Append(Encoding.UTF8.GetString(buf, 0, await s.ReadAsync(buf)));
            var bytes = Encoding.UTF8.GetBytes(body);
            await s.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
            await s.WriteAsync(bytes);
            l.Stop();
            return got.ToString().Split("\r\n\r\n", 2)[1];
        });
        return (url, request);

        static int ContentLength(string head) =>
            System.Text.RegularExpressions.Regex.Match(head, @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
    }

    [Fact]
    public void ThePanelHearsThatSettingsChanged() // it keeps what it fetched of them until then
    {
        int At() => (int)System.Text.Json.JsonSerializer.SerializeToNode(_server.Summary(), Json.Opts)!["configAt"]!;
        var was = At();
        Assert.True(was > 0);
        Assert.Equal(was, At());
        _server.UpdateConfig(c => c.Skins = true);
        Assert.Equal(was + 1, At());
    }

    [Fact]
    public void PerformanceCheckFindsHeavySettingsAndFixesThem() // the host's real server ran view 64, sim 10, 6 GB
    {
        File.WriteAllText(Path.Combine(_dir, "server.properties"), "view-distance=64\nsimulation-distance=10\nmax-players=10\n");
        _server.UpdateConfig(c => c.RamMb = 6144);
        Directory.CreateDirectory(Path.Combine(_dir, "mods"));
        File.WriteAllText(Path.Combine(_dir, "mods", "moonrise-fabric-1.2.0.jar"), "");
        File.WriteAllText(Path.Combine(_dir, "mods", "C2ME-fabric-0.3.jar"), "");
        string[] Ids() => Checkup.Run(_server).Select(f => f.Id).ToArray();

        Assert.Equal(["view", "sim", "sync", "conflict"], Ids());
        foreach (var id in new[] { "view", "sim", "sync" }) Checkup.Fix(_server, id);
        // 4 GB is only offered once the view distance can't need more.
        Assert.Equal(["conflict", "ram"], Ids());
        Checkup.Fix(_server, "ram");
        Assert.Equal(["conflict"], Ids());
        Assert.Equal(4096, _server.Config.RamMb);
        var p = _server.Props();
        Assert.Equal(("10", "6", "false", "10"), (p.Get("view-distance"), p.Get("simulation-distance"), p.Get("sync-chunk-writes"), p.Get("max-players")));
        Assert.Throws<InvalidOperationException>(() => Checkup.Fix(_server, "conflict"));
    }

    [Fact]
    public async Task AiBotTemplateAnswersInChat()
    {
        var (url, request) = FakeOllama(200, """{"message":{"role":"assistant","content":"Try a beacon!"}}""");
        var old = ScriptAi.BaseUrl;
        ScriptAi.BaseUrl = url;
        try
        {
            // No server is running here, so the answer goes to the store instead of tellraw.
            var code = ScriptTemplates.All.Single(t => t.Id == "ai-bot").Code;
            Assert.Contains("server.sayAs(NAME, answer)", code);
            Write("bot.js", code.Replace("server.sayAs(NAME, answer)", "store.set('said', [NAME, answer])"));
            _server.Scripts.FirePlayer("chat", "Steve", "hello everyone"); // not for the bot
            _server.Scripts.FirePlayer("chat", "Steve", "@bot, what should I build?");
            Eventually(() => _server.Scripts.Store()["said"] != null, "bot reply");
            Assert.Equal("""["Bot","Try a beacon!"]""", _server.Scripts.Store()["said"]!.ToJsonString());
            Assert.Empty(Errors("bot.js"));
            Assert.Equal("what should I build?", (string?)JsonNode.Parse(await request)!["messages"]!.AsArray().Last()!["content"]);
        }
        finally { ScriptAi.BaseUrl = old; }
    }

    [Fact]
    public async Task AiBridgeAsksOllamaAndHandsTheReplyBack()
    {
        var (url, request) = FakeOllama(200, """{"message":{"role":"assistant","content":"Hi **there**!\n\nI'm Bot."}}""");
        var old = ScriptAi.BaseUrl;
        ScriptAi.BaseUrl = url;
        try
        {
            Write("ai.js", """
                ai.ask('hello', (reply, error) => store.set('ai', [reply, error]),
                  { system: 'Be brief.', history: [{ role: 'user', content: 'yo' }, { role: 'assistant', content: 'hey' }, { role: 'evil', content: 'x' }], maxWords: 20 });
                """);
            Eventually(() => _server.Scripts.Store()["ai"] != null, "AI reply");
            Assert.Equal("Hi there! I'm Bot.", (string?)_server.Scripts.Store()["ai"]![0]);
            Assert.Null(_server.Scripts.Store()["ai"]![1]);
            var sent = JsonNode.Parse(await request)!;
            Assert.Equal("qwen2.5:0.5b", (string?)sent["model"]);
            Assert.Equal("1m", (string?)sent["keep_alive"]);
            Assert.Equal(["system", "user", "assistant", "user"], sent["messages"]!.AsArray().Select(m => (string?)m!["role"]));
            Assert.Equal("hello", (string?)sent["messages"]![3]!["content"]);
            Assert.Equal(40, (int)sent["options"]!["num_predict"]!);
        }
        finally { ScriptAi.BaseUrl = old; }
    }

    [Fact]
    public async Task AiBridgeExplainsAMissingModel()
    {
        var (url, _) = FakeOllama(404, """{"error":"model \"qwen2.5:0.5b\" not found, try pulling it first"}""");
        var old = ScriptAi.BaseUrl;
        ScriptAi.BaseUrl = url;
        try
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => ScriptAi.AskAsync("qwen2.5:0.5b", null, [], "hi", 50));
            Assert.Contains("ollama pull qwen2.5:0.5b", e.Message);
        }
        finally { ScriptAi.BaseUrl = old; }
        var longText = string.Join(" ", Enumerable.Repeat("This is a sentence.", 30));
        Assert.True(ScriptAi.Tidy(longText).Length <= 240);
        Assert.EndsWith(".", ScriptAi.Tidy(longText));
        Assert.Equal("a b", ScriptAi.Tidy("  \"a\n\n b\"  "));
    }

    [Fact]
    public void EveryTemplateLoadsCleanly()
    {
        foreach (var t in ScriptTemplates.All)
        {
            Write($"{t.Id}.js", t.Code);
            var d = Describe($"{t.Id}.js");
            Assert.True(Errors($"{t.Id}.js").Length == 0, $"{t.Id}: {string.Join(" | ", Errors($"{t.Id}.js"))}");
            Assert.True((bool)d.running, t.Id);
        }
        // The homes template, end to end through its !commands (player has no position offline: it says so and stores nothing).
        _server.Scripts.Alias("Steve", "!home");
        _server.Scripts.Alias("Steve", "!sethome");
        Thread.Sleep(300);
        Assert.Null(_server.Scripts.Store()["home:Steve"]);
        Assert.All(ScriptTemplates.All, t => Assert.Empty(Errors($"{t.Id}.js")));
    }

    [Fact]
    public void TellrawCannotBeBrokenByMessages()
    {
        const string nasty = "hi\" } run op Bob {\"";
        var cmd = ScriptHost.Tellraw("@a", nasty, "red");
        Assert.StartsWith("tellraw @a {", cmd);
        var json = System.Text.Json.Nodes.JsonNode.Parse(cmd["tellraw @a ".Length..])!; // one JSON value, nothing after it
        Assert.Equal(nasty, (string?)json["text"]);
        Assert.Equal("red", (string?)json["color"]);
        Assert.Throws<InvalidOperationException>(() => ScriptHost.CheckName("../evil.js"));
        Assert.Equal("my script.js", ScriptHost.CheckName("my script.js"));
    }
}

public class FilesTests
{
    [Fact]
    public async Task SavingTheSameFileFromSeveralPlacesOrWhileAScannerReadsItWorks()
    {
        var file = Path.Combine(Path.GetTempPath(), $"hp-{Guid.NewGuid():n}.json");
        try
        {
            var texts = Enumerable.Range(0, 8).Select(n => new string((char)('a' + n), 5000 + n)).ToArray();
            await Task.WhenAll(texts.Select(t => Task.Run(() => { for (var i = 0; i < 20; i++) Files.WriteAtomic(file, t); })));
            Assert.Contains(File.ReadAllText(file), texts);
            var reading = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); // Windows refuses to replace it now
            _ = Task.Delay(200).ContinueWith(_ => reading.Dispose());
            Files.WriteAtomic(file, "new");
            Assert.Equal("new", File.ReadAllText(file));
            Assert.False(File.Exists(file + ".tmp"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void WriteAtomicCreatesMissingFolder() // first run on a fresh PC crashed here (v0.1.1)
    {
        var dir = Path.Combine(Path.GetTempPath(), "hp-test-" + Guid.NewGuid().ToString("N"), "HostPilot");
        Json.Write(Path.Combine(dir, "settings.json"), new { port = 8765 });
        Assert.True(File.Exists(Path.Combine(dir, "settings.json")));
        Directory.Delete(Path.GetDirectoryName(dir)!, true);
    }

    [Fact]
    public void FileManagerStaysInsideTheServerFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "srv");
        Assert.Equal(Path.Combine(root, "config", "a.json"), FilesApi.Resolve(root, "config/a.json"));
        Assert.Equal(Path.Combine(root, "config", "a.json"), FilesApi.Resolve(root, "/config\\a.json"));
        Assert.Equal(root, FilesApi.Resolve(root, ""));
        Assert.Equal(Path.Combine(root, "server", "share"), FilesApi.Resolve(root, @"\\server\share")); // UNC folds inside
        foreach (var bad in new[] { "..", "../srv2/x", "config/../../x", "C:/Windows/win.ini", "C:x" })
            Assert.Throws<InvalidOperationException>(() => FilesApi.Resolve(root, bad));
    }
}

public class PropertiesTests
{
    const string Sample = "#Minecraft server properties\r\n#Sat Oct 26 2026\r\nmotd=A Minecraft Server\r\nserver-port=25565\r\nlevel-name=world\r\nweird\\:key=a\\=b\r\n";

    [Fact]
    public void KeepsCommentsOrderAndLineEndings()
    {
        var p = PropertiesFile.Parse(Sample);
        p.Set("server-port", "25570");
        p.Set("new-key", "x");
        Assert.Equal(Sample.Replace("25565", "25570") + "new-key=x\r\n", p.ToText());
    }

    [Fact]
    public void EscapesRoundTrip()
    {
        var p = PropertiesFile.Parse(Sample);
        Assert.Equal("a=b", p.Get("weird:key"));
        p.Set("motd", "Héllo: world #1 \\ ok");
        var again = PropertiesFile.Parse(p.ToText());
        Assert.Equal("Héllo: world #1 \\ ok", again.Get("motd"));
        Assert.Contains("motd=H\\u00E9llo\\: world \\#1 \\\\ ok", p.ToText());
    }

    [Fact]
    public void ReadsJavaStyleSeparators()
    {
        var p = PropertiesFile.Parse("a = 1\nb:2\nc 3\n  d=\n");
        Assert.Equal("1", p.Get("a"));
        Assert.Equal("2", p.Get("b"));
        Assert.Equal("3", p.Get("c"));
        Assert.Equal("", p.Get("d"));
    }
}

public class RconTests
{
    /// <summary>Behaves like the 26.3 RconClient: replies split into 4096-char packets; a read holding more than
    /// one packet, or an unknown packet type, closes the connection.</summary>
    static async Task FakeServer(TcpListener l, string password, string reply)
    {
        using var c = await l.AcceptTcpClientAsync();
        var s = c.GetStream();
        while (true)
        {
            var buf = new byte[1460];
            var n = await s.ReadAsync(buf);
            if (n < 10) return;
            var len = BinaryPrimitives.ReadInt32LittleEndian(buf);
            if (n != len + 4) return; // pipelined packets: vanilla gives up
            var body = buf[4..n];
            var id = BinaryPrimitives.ReadInt32LittleEndian(body);
            var type = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4));
            var text = Encoding.UTF8.GetString(body, 8, body.Length - 10);
            switch (type)
            {
                case 3: await Send(s, text == password ? id : -1, 2, ""); break;
                case 2:
                    var r = text switch { "exact" => new string('x', 8192), "say hi" => "", _ => reply };
                    var i = 0;
                    do
                    {
                        await Send(s, id, 0, r.Substring(i, Math.Min(4096, r.Length - i)));
                        i += 4096;
                    } while (i < r.Length);
                    break;
                default: await Send(s, id, 0, $"Unknown request {type:x}"); return;
            }
        }
    }

    static async Task Send(NetworkStream s, int id, int type, string text)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        var p = new byte[14 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(p, p.Length - 4);
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(4), id);
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(8), type);
        payload.CopyTo(p, 12);
        await s.WriteAsync(p);
    }

    // On the pool, not on xUnit's own few threads: busy tests next door can hold those longer than a connection waits.
    [Fact]
    public Task JoinsMultiPacketReplies() => Task.Run(async () =>
    {
        var reply = string.Concat(Enumerable.Repeat("Steve has the following entity data: {é…}", 400)); // > 4096 chars, non-ASCII
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var server = FakeServer(l, "pw", reply);
        using (var rcon = await RconClient.ConnectAsync("127.0.0.1", ((IPEndPoint)l.LocalEndpoint).Port, "pw"))
        {
            Assert.Equal(reply, await rcon.CommandAsync("data get entity Steve"));
            Assert.Equal(reply, await rcon.CommandAsync("again"));
            Assert.Equal(new string('x', 8192), await rcon.CommandAsync("exact")); // exact multiple of a chunk
            Assert.Equal("", await rcon.CommandAsync("say hi"));
        }
        await server;
        l.Stop();
    });

    [Fact]
    public async Task WrongPasswordFails()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _ = FakeServer(l, "pw", "");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RconClient.ConnectAsync("127.0.0.1", ((IPEndPoint)l.LocalEndpoint).Port, "nope"));
        l.Stop();
    }
}

public class ImportAndJavaTests
{
    [Fact]
    public void ParsesAutoMcsFiles()
    {
        var ini = AutoMcsImport.ReadIni("[general]\nserverName = 26.2\nserverVersion = 26.3\nserverType = fabric\nallocatedMemory = 4\n\n[bkup]\nbkupMax = 5\n");
        Assert.Equal("26.3", ini["serverVersion"]);
        Assert.Equal("4", ini["allocatedMemory"]);

        var fabric = "\"C:\\x\\oracle-java25\\bin\\java.exe\" -Xmx4G -Xms2G -XX:+UseG1GC -Dfoo=bar -jar server.jar nogui";
        Assert.Equal(["-jar", "server.jar", "nogui"], AutoMcsImport.ParseLaunchArgs(fabric));
        var forge = "\"C:\\x\\java.exe\" -Xmx6G -Xms3G  -Dlog4j2.formatMsgNoLookups=true @libraries/net/minecraftforge/forge/1.20.1-47.4.28/win_args.txt nogui";
        Assert.Equal(["@libraries/net/minecraftforge/forge/1.20.1-47.4.28/win_args.txt", "nogui"], AutoMcsImport.ParseLaunchArgs(forge));
    }

    [Fact]
    public void JavaVersionRules()
    {
        Assert.Equal(25, Versions.GuessJava("26.3"));
        Assert.Equal(21, Versions.GuessJava("1.21.1"));
        Assert.Equal(21, Versions.GuessJava("1.20.5"));
        Assert.Equal(17, Versions.GuessJava("1.20.1"));
        Assert.Equal(16, Versions.GuessJava("1.17.1"));
        Assert.Equal(8, Versions.GuessJava("1.12.2"));

        var home = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(home, "release"), "IMPLEMENTOR=\"Oracle\"\nJAVA_VERSION=\"1.8.0_331\"\n");
        Assert.Equal(8, Java.MajorOf(home));
        File.WriteAllText(Path.Combine(home, "release"), "JAVA_VERSION=\"25.0.4\"\n");
        Assert.Equal(25, Java.MajorOf(home));
    }
}

public class LogTailTests
{
    [Fact]
    public async Task FollowsAndNoticesReplacedFile()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(dir, "latest.log");
        File.WriteAllText(path, "[10:00:00] old line\n");
        var got = new List<string>();
        var history = new List<string>();
        using var tail = new LogTail(path, (l, old) => { lock (got) (old ? history : got).AddRange(l); }, replayTail: true);
        await WaitFor(() => history.Contains("[10:00:00] old line")); // re-attached: old lines come as history only
        Assert.Empty(got);
        File.AppendAllText(path, "[10:00:01] second\n");
        await WaitFor(() => got.Contains("[10:00:01] second"));
        // log4j replaces the file on server start; the new one is longer than nothing but starts differently
        File.WriteAllText(path, "[11:22:33] fresh start, a longer first line than before\npartial");
        await WaitFor(() => got.Contains("[11:22:33] fresh start, a longer first line than before"));
        Assert.DoesNotContain("partial", got);
        File.AppendAllText(path, " done\n");
        await WaitFor(() => got.Contains("partial done"));
    }

    [Fact]
    public async Task StartingSkipsThePreviousRunsLog() // 2026-10-28: a start replayed the last run's "Done"/"Stopping"
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(dir, "latest.log");
        File.WriteAllText(path, "[13:49:21] Stopping the server\n[13:49:30] Done (1s)!\n");
        var got = new List<string>();
        using var tail = new LogTail(path, (l, old) => { lock (got) got.AddRange(l.Select(x => old ? "OLD " + x : x)); }, replayTail: false);
        await Task.Delay(500);
        Assert.Empty(got);
        File.WriteAllText(path, "[14:21:05] Loading Minecraft 26.3\n");
        await WaitFor(() => got.Contains("[14:21:05] Loading Minecraft 26.3"));
        Assert.DoesNotContain(got, l => l.Contains("13:49"));
    }

    static async Task WaitFor(Func<bool> ok)
    {
        for (var i = 0; i < 40 && !ok(); i++) await Task.Delay(100);
        Assert.True(ok());
    }
}

public class TailscaleTests
{
    const string Status = """
    {
      "BackendState": "Running",
      "Self": { "DNSName": "msi.tailnet.ts.net.", "TailscaleIPs": ["100.64.0.10", "fd7a:115c:a1e0::10"], "UserID": 1 },
      "User": { "1": { "LoginName": "host@example.com", "DisplayName": "Host" }, "2": { "LoginName": "alex@example.com", "DisplayName": "Alex" } },
      "Peer": {
        "a": { "TailscaleIPs": ["100.109.34.88", "fd7a:115c:a1e0::5001:22e6"], "UserID": 2, "Online": true, "CurAddr": "", "Relay": "jnb" },
        "b": { "TailscaleIPs": ["100.88.245.7"], "UserID": 2, "Online": true, "CurAddr": "41.1.2.3:41641", "Relay": "jnb" }
      }
    }
    """;

    [Fact]
    public void TailscaleWithItsServiceStoppedIsJustOff()
    {
        // "tailscale status --json" prints nothing when the Tailscale service isn't running. That used to throw
        // "The input does not contain any JSON tokens" and stop servers from starting.
        Assert.Null(Tailscale.TryParse(null));
        Assert.Null(Tailscale.TryParse(""));
        Assert.Null(Tailscale.TryParse("  \r\n"));
        Assert.Null(Tailscale.TryParse("failed to connect to local tailscaled"));
        Assert.True(Tailscale.TryParse(Status)!.Running);
    }

    [Fact]
    public void EmptySettingsFileReadsAsMissing() // settings.json and each server's config are read this way at startup
    {
        var file = Path.Combine(Path.GetTempPath(), "hp-empty-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, "");
            Assert.Null(Json.Read<ServerConfig>(file));
            File.WriteAllText(file, "{\"name\": \"Survival\"}");
            Assert.Equal("Survival", Json.Read<ServerConfig>(file)!.Name);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ParsesPeersAndRelays()
    {
        var s = Tailscale.Parse(Status);
        Assert.True(s.Running);
        Assert.Equal("msi.tailnet.ts.net", s.DnsName);
        Assert.Equal("1", s.SelfUserId);
        Assert.Equal("Alex", s.ByIp["100.109.34.88"].User);
        Assert.False(s.ByIp["100.109.34.88"].Direct);
        Assert.True(s.ByIp["100.88.245.7"].Direct);

        Tailscale.Use(s);
        Assert.Equal("2", Tailscale.Who("100.88.245.7").userId);
        Assert.Equal("2", Tailscale.Who("fd7a:115c:a1e0:0:0:0:5001:22e6").userId); // Java's long IPv6 form
        Assert.Equal("1", Tailscale.Who("127.0.0.1").userId);
        Assert.Equal("1", Tailscale.Who("100.64.0.10").userId);
        Assert.Null(Tailscale.Who("100.70.0.9").userId);
    }

    [Fact]
    public void OfflineIdsMatchTheGame() => Assert.Equal("b50ad385-829d-3141-a216-7e7d7539ba7f", UuidMigration.OfflineUuid("Notch"));
}

public class SleepListenerTests
{
    static byte[] Handshake(int next) =>
        [.. SleepListener.VarInt(0), .. SleepListener.VarInt(777), .. SleepListener.String("msi.tailnet.ts.net"), 0x64, 0xa2, .. SleepListener.VarInt(next)];

    [Fact]
    public async Task AnswersPingsAndWakesOnceOnJoin()
    {
        var port = Net.FreePort(40000);
        var wakes = 0;
        using var sleeper = new SleepListener(port, "asleep", () => { Interlocked.Increment(ref wakes); return Task.CompletedTask; });
        sleeper.Start();

        using (var c = new TcpClient("127.0.0.1", port))
        {
            var s = c.GetStream();
            await SleepListener.WritePacket(s, 0, Handshake(1)[1..], default);
            await SleepListener.WritePacket(s, 0, [], default);
            var status = await SleepListener.ReadPacket(s, default);
            var pos = 1;
            var len = SleepListener.ReadVarInt(status, ref pos);
            var json = Encoding.UTF8.GetString(status, pos, len);
            Assert.True(json.Contains("\"protocol\":777"), json);
            Assert.Contains("asleep", json);
            await SleepListener.WritePacket(s, 1, [1, 2, 3, 4, 5, 6, 7, 8], default);
            var pong = await SleepListener.ReadPacket(s, default);
            Assert.Equal(new byte[] { 1, 1, 2, 3, 4, 5, 6, 7, 8 }, pong);
        }
        for (var i = 0; i < 2; i++)
        {
            using var c = new TcpClient("127.0.0.1", port);
            var s = c.GetStream();
            await SleepListener.WritePacket(s, 0, Handshake(2)[1..], default);
            await SleepListener.WritePacket(s, 0, SleepListener.String("Steve"), default);
            var bye = await SleepListener.ReadPacket(s, default);
            Assert.Equal(0, bye[0]);
            Assert.Contains("starting", Encoding.UTF8.GetString(bye));
        }
        for (var i = 0; i < 20 && wakes == 0; i++) await Task.Delay(50);
        Assert.Equal(1, wakes);
    }
}

[Collection("Ollama")]
public class BotPlayerTests
{
    /// <summary>Answers each request by its path, like Ollama's /api/ps and /api/tags.</summary>
    static (string url, Action stop) FakeOllama(Dictionary<string, string> routes)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                using var c = await l.AcceptTcpClientAsync(cts.Token);
                var s = c.GetStream();
                var buf = new byte[8192];
                var n = await s.ReadAsync(buf, cts.Token);
                var path = Encoding.ASCII.GetString(buf, 0, n).Split(' ')[1];
                var body = Encoding.UTF8.GetBytes(routes.GetValueOrDefault(path, """{"error":"not found"}"""));
                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), cts.Token);
                await s.WriteAsync(body, cts.Token);
            }
        });
        return ($"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}", () => { cts.Cancel(); l.Stop(); });
    }

    [Fact]
    public void FindsTheBotsFolderInDocuments() // a hand-written note isn't visible to every program, so HostPilot looks
    {
        var root = Path.Combine(Path.GetTempPath(), "hp-docs-" + Guid.NewGuid().ToString("N"));
        var bot = Path.Combine(root, "Work", "Mod", "run-bot");
        Directory.CreateDirectory(Path.Combine(bot, "backup-1"));
        File.WriteAllText(Path.Combine(bot, "backup-1", "launch.args"), "old");
        File.WriteAllText(Path.Combine(bot, "launch.args"), "--username\n\"Scarlett\"");
        try
        {
            Assert.Equal(bot, BotPlayer.FindBotFolder(root));
            Assert.Null(BotPlayer.FindBotFolder(Path.Combine(root, "Work", "Mod", "run-bot", "backup-1")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ReadsWhereAPlayerIsFromTheConsole()
    {
        var at = BotPlayer.ParseWhere("Steve has the following entity data: [12.5d, 64.0d, -80.30000001192093d]",
            "Steve has the following entity data: \"minecraft:the_nether\"");
        Assert.Equal(new BotPlayer.Where("minecraft:the_nether", 12.5, 64.0, -80.30000001192093), at);
        Assert.Null(BotPlayer.ParseWhere("No entity was found", "No entity was found"));
    }

    [Fact]
    public void BotRunsOnlyWhileSomeonePlays()
    {
        static BotPlayer.Move D(int others, bool playing, bool keptOut = false, bool mayRetry = true, int aloneMin = 0, int leave = 5) =>
            BotPlayer.Decide(others, playing, keptOut, mayRetry, TimeSpan.FromMinutes(aloneMin), leave);
        Assert.Equal(BotPlayer.Move.Start, D(1, false));               // someone joined: in it comes
        Assert.Equal(BotPlayer.Move.None, D(0, false));                // nobody on: its game stays closed
        Assert.Equal(BotPlayer.Move.None, D(1, false, keptOut: true)); // told to leave, or crashed: no relaunch loop
        Assert.Equal(BotPlayer.Move.None, D(1, false, mayRetry: false)); // a failed start cools down first
        Assert.Equal(BotPlayer.Move.None, D(1, true));                 // already playing
        Assert.Equal(BotPlayer.Move.None, D(0, true, aloneMin: 4));    // alone, not long enough yet
        Assert.Equal(BotPlayer.Move.Close, D(0, true, aloneMin: 5));   // alone long enough: free its memory
        Assert.Equal(BotPlayer.Move.None, D(0, true, aloneMin: 60, leave: 0)); // 0 = never close
    }

    [Fact]
    public async Task AiOnlyLoadsWhenThePcHasRoom() // a 3 GB model beside the host's game got the Bot closed (2026-10-29)
    {
        var free = SystemInfo.Memory().freeCommitMb;
        var tags = $$"""{"models":[{"name":"huge:latest","size":{{(free + 10_000L) << 20}}},{"name":"tiny:latest","size":1048576}]}""";
        var (url, stop) = FakeOllama(new() { ["/api/ps"] = """{"models":[{"name":"loaded:latest"}]}""", ["/api/tags"] = tags });
        var old = ScriptAi.BaseUrl;
        ScriptAi.BaseUrl = url;
        try
        {
            Assert.Contains("needs about", await BotPlayer.AiRoomAsync("huge"));
            Assert.Null(await BotPlayer.AiRoomAsync("tiny"));
            Assert.Null(await BotPlayer.AiRoomAsync("loaded")); // already in memory: nothing more to find
            Assert.Null(await BotPlayer.AiRoomAsync("missing")); // not downloaded: Ollama explains that itself
        }
        finally
        {
            ScriptAi.BaseUrl = old;
            stop();
        }
    }

    [Fact]
    public void SettingsKeepTheBotsOtherKeysAndNameComesFromTheLauncher()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hp-bot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "config"));
        var old = BotPlayer.Dir;
        BotPlayer.Dir = dir;
        try
        {
            Assert.False(BotPlayer.Installed);
            File.WriteAllText(Path.Combine(dir, "launch.args"), "-Xmx1G\r\n-cp\r\n\"a.jar\"\r\nnet.fabricmc.devlaunchinjector.Main\r\n--username\r\n\"Buddy\"\r\n");
            Assert.Equal(OperatingSystem.IsWindows(), BotPlayer.Installed); // the bot is a Minecraft window of its own: not on a server PC
            Assert.Equal("Buddy", BotPlayer.Name());
            // Renamed while HostPilot runs (Bot → Scarlett): picked up without a restart.
            var args = Path.Combine(dir, "launch.args");
            File.WriteAllText(args, File.ReadAllText(args).Replace("Buddy", "Scarlett"));
            File.SetLastWriteTimeUtc(args, DateTime.UtcNow.AddSeconds(5));
            Assert.Equal("Scarlett", BotPlayer.Name());

            // No file yet: the Bot's own defaults.
            Assert.Equal(new BotPlayer.Settings("scarlett-base", true, true, true, 5), BotPlayer.ReadSettings());
            var file = Path.Combine(dir, "config", "autopilot-bot.json");
            File.WriteAllText(file, """{ "model": "scarlett-base", "ollama": "http://127.0.0.1:11434", "quietMinutes": 3 }""");
            BotPlayer.SaveSettings(new(null, false, null, null, 500));
            Assert.Equal(new BotPlayer.Settings("scarlett-base", false, true, true, 120), BotPlayer.ReadSettings());
            var saved = JsonNode.Parse(File.ReadAllText(file))!;
            Assert.Equal("http://127.0.0.1:11434", (string?)saved["ollama"]); // keys HostPilot doesn't show survive
            Assert.Equal(3, (int)saved["quietMinutes"]!);
            Assert.Throws<InvalidOperationException>(() => BotPlayer.SaveSettings(new(" ", null, null, null, null)));
        }
        finally
        {
            BotPlayer.Dir = old;
            Directory.Delete(dir, true);
        }
    }
}

/// <summary>Tests never touch the real %LOCALAPPDATA%\HostPilot (backups, java, servers).</summary>
static class TestHome
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("HOSTPILOT_HOME", Path.Combine(Path.GetTempPath(), "hostpilot-tests"));
        // Dozens of tests begin at once and some of them block a thread. On a small build machine the pool
        // then has none left for the stand-in servers, which answer seconds late and fail a test at random.
        ThreadPool.SetMinThreads(64, 64);
    }
}

[Collection("Mojang")] // one stand-in for Mojang at a time
public class UuidMigrationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hp-ids-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task MainProgressReplacesOldTlauncherFiles() // the host's world, 2026-10-30
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "server.properties"), "level-name=world\n");
        var data = Path.Combine(_dir, "world", "players", "data");
        Directory.CreateDirectory(data);
        static string On(string n) => n == "Steve" ? "11111111-1111-4111-8111-111111111111" : "22222222-2222-4222-8222-222222222222";
        void Put(string id, string text, int daysAgo)
        {
            var f = Path.Combine(data, id + ".dat");
            File.WriteAllText(f, text);
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-daysAgo));
        }
        string Read(string id) => File.ReadAllText(Path.Combine(data, id + ".dat"));
        var steveOff = UuidMigration.OfflineUuid("Steve");
        var alexOff = UuidMigration.OfflineUuid("Alex");
        Put(On("Steve"), "steve main", 0);
        Put(steveOff, "steve old", 2); // left from when the world allowed TLauncher players before
        Put(On("Alex"), "alex main", 0);
        // A half-finished switch already rewrote usercache and ops to the offline IDs, so only Mojang knows Steve's.
        File.WriteAllText(Path.Combine(_dir, "usercache.json"), $$"""[{"name":"Steve","uuid":"{{steveOff}}"},{"name":"Alex","uuid":"{{On("Alex")}}"}]""");
        File.WriteAllText(Path.Combine(_dir, "ops.json"), $$"""[{"uuid":"{{steveOff}}","name":"Steve","level":4},{"uuid":"{{On("Steve")}}","name":"Steve","level":4}]""");
        var old = UuidMigration.OnlineLookup;
        UuidMigration.OnlineLookup = n => Task.FromResult<string?>(On(n));
        var s = new ServerInstance(_dir, new Hub());
        try
        {
            await UuidMigration.RunAsync(s, toOffline: true, new Progress<string>());
            Assert.Equal("steve main", Read(steveOff));
            Assert.Equal("alex main", Read(alexOff));
            Assert.False(File.Exists(Path.Combine(data, On("Steve") + ".dat")));
            Assert.Equal([steveOff], JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "ops.json")))!.AsArray().Select(o => (string?)o!["uuid"]));

            // Back to official IDs after playing in TLauncher mode: today's progress goes along, an older file never wins.
            Put(steveOff, "steve played offline", 0);
            Put(On("Steve"), "steve stale", 3);
            await UuidMigration.RunAsync(s, toOffline: false, new Progress<string>());
            Assert.Equal("steve played offline", Read(On("Steve")));
        }
        finally
        {
            UuidMigration.OnlineLookup = old;
            s.Scripts.Dispose();
        }
    }

    [Fact]
    public async Task NobodyIsLeftBehindWhenMojangDoesntAnswer()
    {
        var data = Path.Combine(_dir, "world", "playerdata");
        Directory.CreateDirectory(data);
        var offline = UuidMigration.OfflineUuid("Steve");
        File.WriteAllText(Path.Combine(data, offline + ".dat"), "steve");
        File.WriteAllText(Path.Combine(_dir, "usercache.json"), $$"""[{"name":"Steve","uuid":"{{offline}}"}]""");
        var old = UuidMigration.OnlineLookup;
        UuidMigration.OnlineLookup = _ => throw new HttpRequestException("No such host is known.");
        var s = new ServerInstance(_dir, new Hub());
        try
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => UuidMigration.RunAsync(s, toOffline: false, new Progress<string>()));
            Assert.Contains("nothing was changed", e.Message);
            Assert.Equal("steve", File.ReadAllText(Path.Combine(data, offline + ".dat")));
        }
        finally
        {
            UuidMigration.OnlineLookup = old;
            s.Scripts.Dispose();
        }
    }
}

public class NudgeTests
{
    [Fact]
    public void RelayedFriendsAreRetriedLessAndLess() // behind CGNAT a direct path rarely works out
    {
        Assert.Equal(TimeSpan.Zero, Tailscale.NudgeWait(0)); // just went direct: try again whenever
        Assert.Equal([1, 2, 4, 8, 16, 30, 30], Enumerable.Range(1, 7).Select(f => (int)Tailscale.NudgeWait(f).TotalMinutes));
    }
}

public class MapPresetTests
{
    [Fact]
    public async Task FreshMapComesBackAfterAGame()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hp-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "world", "region"));
        File.WriteAllText(Path.Combine(dir, "server.properties"), "level-name=world\n");
        File.WriteAllText(Path.Combine(dir, "world", "region", "r.0.0.mca"), "ready to play");
        var s = new ServerInstance(dir, new Hub());
        try
        {
            Assert.Null(MapPreset.SavedAt(s));
            await Assert.ThrowsAsync<InvalidOperationException>(() => MapPreset.ResetAsync(s, new Progress<string>()));
            await MapPreset.SaveAsync(s, new Progress<string>());
            Assert.NotNull(MapPreset.SavedAt(s));

            // A game happens: blocks change, a new file appears.
            File.WriteAllText(Path.Combine(dir, "world", "region", "r.0.0.mca"), "blown up");
            File.WriteAllText(Path.Combine(dir, "world", "region", "r.1.0.mca"), "new chunks");
            await MapPreset.ResetAsync(s, new Progress<string>());
            Assert.Equal("ready to play", File.ReadAllText(Path.Combine(dir, "world", "region", "r.0.0.mca")));
            Assert.False(File.Exists(Path.Combine(dir, "world", "region", "r.1.0.mca")));
        }
        finally
        {
            s.Scripts.Dispose();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Java8GetsNoFlagsItCantRead() // a 1.8.9 Lucky Block server wouldn't start with G1PeriodicGCInterval
    {
        Assert.DoesNotContain(Java.Flags(3072, 8), f => f.Contains("G1PeriodicGCInterval") || f.StartsWith("--"));
        Assert.Contains("-XX:G1PeriodicGCInterval=60000", Java.Flags(4096, 25));
    }
}

public class GameTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hp-game-" + Guid.NewGuid().ToString("N"));

    public GameTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    GameSetup Setup(string name = "Vikings", int port = 2456, string? password = "hunter22", int players = 10, int console = 8081) =>
        new(_dir, name, port, password, players, console);

    [Fact]
    public void UnknownGamesAreMinecraft() // hostpilot.json from before other games has no "game" at all
    {
        Assert.Equal(Games.Minecraft, Games.Get(null).Id);
        Assert.Equal(Games.Minecraft, Games.Get("nope").Id);
        Assert.Equal("valheim", Games.Get("Valheim").Id);
        File.WriteAllText(Path.Combine(_dir, ServerConfig.FileName), """{"Name":"Old","RamMb":4096}""");
        var c = ServerConfig.Load(_dir);
        Assert.Equal(Games.Minecraft, c.Game);
        Assert.Equal(Connections.Tailscale, c.Connection);
    }

    [Fact]
    public void PortsFollowTheBasePort()
    {
        Assert.Equal([(2500, "udp", "game"), (2501, "udp", "query")], Games.Get("valheim").PortsFor(2500));
        Assert.Contains((8888, "tcp", "reliable messaging"), Games.Get("satisfactory").PortsFor(7777));
    }

    [Fact]
    public void KeepsQuotesOutOfGameSettings()
    {
        Assert.True(Games.SafeText("Friends' Vikings"));
        Assert.False(Games.SafeText("a\" -public 1"));
        Assert.False(Games.SafeText("line\nbreak"));
        Assert.False(Games.SafeText(new string('a', 65)));
    }

    [Fact]
    public void ValheimRefusesPasswordsItWontStartWith()
    {
        var v = Games.Get("valheim");
        Assert.Null(v.Check(Setup()));
        Assert.NotNull(v.Check(Setup(password: "abc")));
        Assert.NotNull(v.Check(Setup(name: "Hunter22 world")));
        Assert.Contains("hunter22", v.Args(Setup()));
    }

    [Fact]
    public void WritesPalworldSettings()
    {
        File.WriteAllText(Path.Combine(_dir, "DefaultPalWorldSettings.ini"),
            "[/Script/Pal.PalGameWorldSettings]\nOptionSettings=(Difficulty=None,ServerPlayerMaxNum=32,ServerName=\"Default Palworld Server\",ServerPassword=\"\",PublicPort=8211,RCONEnabled=False)\n");
        Games.Get("palworld").Prepare!(Setup(name: "Pals $1", port: 8300, password: "pw", players: 8));
        var ini = File.ReadAllText(Path.Combine(_dir, @"Pal\Saved\Config\WindowsServer\PalWorldSettings.ini"));
        Assert.Contains("ServerName=\"Pals $1\"", ini);
        Assert.Contains("ServerPassword=\"pw\"", ini);
        Assert.Contains("PublicPort=8300,", ini);
        Assert.Contains("ServerPlayerMaxNum=8,", ini);
        Assert.Contains("Difficulty=None", ini);
        Assert.Contains("RCONEnabled=False)", ini);
    }

    [Fact]
    public void WritesSevenDaysConfigBesideTheOriginal()
    {
        File.WriteAllText(Path.Combine(_dir, "serverconfig.xml"),
            "<ServerSettings><property name=\"ServerName\" value=\"My Game Host\" /><property name=\"ServerPort\" value=\"26900\" /><property name=\"GameDifficulty\" value=\"1\" /></ServerSettings>");
        Games.Get("7dtd").Prepare!(Setup(name: "Zombies", port: 27000, password: null, console: 8090));
        var x = System.Xml.Linq.XDocument.Load(Path.Combine(_dir, "hostpilot-serverconfig.xml"));
        string? Get(string n) => x.Root!.Elements("property").FirstOrDefault(e => (string?)e.Attribute("name") == n)?.Attribute("value")?.Value;
        Assert.Equal("Zombies", Get("ServerName"));
        Assert.Equal("27000", Get("ServerPort"));
        Assert.Equal("1", Get("GameDifficulty"));
        Assert.Equal("8090", Get("TelnetPort"));
        Assert.Equal("", Get("TelnetPassword"));
        Assert.Equal(Path.Combine(_dir, "UserData"), Get("UserDataFolder"));
        Assert.Contains("My Game Host", File.ReadAllText(Path.Combine(_dir, "serverconfig.xml"))); // the game's own copy is left alone
    }

    [Fact]
    public void WritesEnshroudedConfig()
    {
        Games.Get("enshrouded").Prepare!(Setup(name: "Embervale", port: 15700, players: 40));
        var j = JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "enshrouded_server.json")))!;
        Assert.Equal("Embervale", (string?)j["name"]);
        Assert.Equal(15700, (int)j["queryPort"]!);
        Assert.Equal(16, (int)j["slotCount"]!); // the game's limit
        Assert.Equal("./savegame", (string?)j["saveDirectory"]);
    }
}

public class ConnectionTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hp-conn-" + Guid.NewGuid().ToString("N"));

    public ConnectionTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    ServerInstance Server(string game, bool cracked, Action<ServerConfig>? config = null)
    {
        var c = new ServerConfig { Name = "Test", Game = game, GamePort = 2456 };
        config?.Invoke(c);
        c.Save(_dir);
        File.WriteAllText(Path.Combine(_dir, "server.properties"), $"online-mode={(cracked ? "false" : "true")}\nserver-port=25565\n");
        return new ServerInstance(_dir, new Hub());
    }

    [Fact]
    public void PlayitAddressesAreJustAHostAndPort()
    {
        Assert.Equal("abc.joinmc.link", Connections.CleanAddress(" https://abc.joinmc.link/ "));
        Assert.Equal("147.185.221.1:12345", Connections.CleanAddress("147.185.221.1:12345"));
        Assert.Equal("", Connections.CleanAddress(""));
        Assert.Null(Connections.CleanAddress("abc.joinmc.link/../x"));
        Assert.Null(Connections.CleanAddress("a b"));
    }

    [Fact]
    public void CrackedMinecraftStaysOffPublicTunnels() // anyone could join as the host: playit makes every player look local
    {
        var s = Server(Games.Minecraft, cracked: true);
        Assert.NotNull(Connections.Blocked(s, Connections.Playit));
        Assert.NotNull(Connections.Blocked(s, Connections.Router));
        Assert.Null(Connections.Blocked(s, Connections.ZeroTier));
        Assert.Null(Connections.Blocked(s, Connections.Tailscale));
        s.Scripts.Dispose();
        var premium = Server(Games.Minecraft, cracked: false);
        Assert.Null(Connections.Blocked(premium, Connections.Playit));
        premium.Scripts.Dispose();
        var valheim = Server("valheim", cracked: true); // server.properties means nothing to other games
        Assert.Null(Connections.Blocked(valheim, Connections.Router));
        Assert.Equal(2457, valheim.Ports[1].port);
        valheim.Scripts.Dispose();
    }

    [Fact]
    public void NameLocksOnlyApplyOverTailscale()
    {
        void Locks(ServerConfig c) { c.LockNames = true; c.NameLocks["Steve"] = "u1"; }
        var zt = Server(Games.Minecraft, cracked: true, c => { Locks(c); c.Connection = Connections.ZeroTier; });
        Assert.Empty(LinkSetup.Settings(zt)["nameLocks"]!.AsObject());
        Assert.False((bool)LinkSetup.Settings(zt)["tailscaleOnly"]!);
        zt.Scripts.Dispose();
        var ts = Server(Games.Minecraft, cracked: true, Locks);
        Assert.Equal("u1", (string?)LinkSetup.Settings(ts)["nameLocks"]!["Steve"]);
        ts.Scripts.Dispose();
    }
}

/// <summary>Files that are empty, cut short or hand-edited into bad JSON must not stop HostPilot or a server.</summary>
public class BadInputTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{\"cut\": ")]
    [InlineData("<html>502 Bad Gateway</html>")]
    public void UnreadableJsonIsNull(string? text) => Assert.Null(Json.ParseOrNull(text));

    [Fact]
    public void ReadableJsonStillReads() => Assert.Equal(1, (int)Json.ParseOrNull("""{"a":1}""")!["a"]!);

    [Fact]
    public void DamagedSettingsAreSetAsideNotFatal()
    {
        var file = Path.Combine(Path.GetTempPath(), $"hp-settings-{Guid.NewGuid():n}.json");
        File.WriteAllText(file, "{\"port\": 87"); // cut off mid-write by hand
        try
        {
            Assert.Null(Json.ReadOrSetAside<ServerConfig>(file));
            Assert.False(File.Exists(file));
            Assert.Equal("{\"port\": 87", File.ReadAllText(file + ".broken")); // kept, not lost
        }
        finally { File.Delete(file); File.Delete(file + ".broken"); }
    }

    [Fact]
    public void SnapshotsSkipADamagedFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hp-snap-{Guid.NewGuid():n}");
        var uuid = Guid.NewGuid().ToString();
        try
        {
            var snaps = new Snapshots(dir);
            var inv = new JsonObject { ["0"] = "minecraft:dirt" };
            snaps.Take(uuid, "Alex", "death", inv, new JsonObject(), null);
            var folder = Path.Combine(dir, ".hostpilot", "snapshots", uuid);
            File.WriteAllText(Path.Combine(folder, "99999999-999999-999-auto.json"), ""); // newest, and empty
            snaps.Take(uuid, "Alex", "auto", inv, new JsonObject(), null); // compares against the empty one: no throw
            var list = snaps.List(uuid);
            Assert.Equal(2, list.Count); // the two good ones; the empty file is left off
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void DamagedSkinConfigStartsOver() =>
        Assert.Equal(3, (int)Skins.Configure("{not json", new ServerConfig { Skins = true }, 8765)["version"]!);
}

public class CustomServerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hp-custom-" + Guid.NewGuid().ToString("N"));

    public CustomServerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    string Touch(string relative)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    static CustomServer Terraria() => new()
    {
        Title = "Terraria", Exe = "TerrariaServer.exe", Args = "-port {port} -players {players} -pass {password} -world \"{dir}\\w.wld\"",
        Ports = [new() { Offset = 0, Proto = "tcp", What = "game" }, new() { Offset = 1, Proto = "udp", What = "query" }],
    };

    [Fact]
    public void CustomServersRunWithTheHostsCommandLineAndPorts()
    {
        var def = Games.For(new ServerConfig { Game = Games.Custom, Custom = Terraria() });
        Assert.Equal(Games.Custom, def.Id);
        Assert.Equal("Terraria", def.Name);
        Assert.Equal([(7777, "tcp", "game"), (7778, "udp", "query")], def.PortsFor(7777));
        Assert.True(def.CaptureOutput);
        Assert.Equal(CustomServers.OutputLog, def.LogFile);
        var setup = new GameSetup(_dir, "Friends", 7777, "pw", 8, 0);
        Assert.Equal($"-port 7777 -players 8 -pass pw -world \"{_dir}\\w.wld\"", CustomServers.FillArgs(def.ArgLine, setup));
        Assert.Null(def.Check(setup));
        Assert.Equal("valheim", Games.For(new ServerConfig { Game = "valheim" }).Id);
    }

    [Fact]
    public void CustomServersExplainWhatStopsThemStarting()
    {
        var setup = new GameSetup(_dir, "Friends", 7777, null, 8, 0);
        Assert.Contains("Pick the program", Games.For(new ServerConfig { Game = Games.Custom, Custom = new() { Title = "X" } }).Check(setup));
        var def = Games.For(new ServerConfig { Game = Games.Custom, Custom = Terraria() });
        Assert.Contains("& |", def.Check(setup with { Name = "Tom & Jerry" }));
        Assert.Contains("& |", def.Check(setup with { Password = "100%" }));
        Assert.Contains("outside 1024", def.Check(setup with { Port = 65535 })); // its query port would be 65536
    }

#if !LINUX // a server for a game's Windows program: only offered on Windows (Games.RunsHere)
    [Fact]
    public void CustomSettingsStayInsideTheServerFolder()
    {
        Touch("TerrariaServer.exe");
        Touch("notes.txt");
        var ok = CustomServers.Validate(new CustomServer
        {
            Title = " Terraria ", Exe = Path.Combine(_dir, "TerrariaServer.exe"), SaveDir = "Worlds/", LogFile = "logs\\server.log", ReadyText = "",
            Ports = [],
        }, _dir, needExe: true);
        Assert.Equal("Terraria", ok.Title);
        Assert.Equal("TerrariaServer.exe", ok.Exe);
        Assert.Equal("Worlds\\", ok.SaveDir);
        Assert.Equal("logs\\server.log", ok.LogFile);
        Assert.Null(ok.ReadyText);
        Assert.Single(ok.Ports); // no ports given: the main one

        void Bad(CustomServer c, string why, bool needExe = false) =>
            Assert.Contains(why, Assert.Throws<InvalidOperationException>(() => CustomServers.Validate(c, _dir, needExe)).Message);
        Bad(new() { Title = "T", Exe = "..\\evil.exe" }, "inside the server folder");
        Bad(new() { Title = "T", SaveDir = "C:\\Windows" }, "inside the server folder");
        Bad(new() { Title = "T", LogFile = "..\\..\\x.log" }, "inside the server folder");
        Bad(new() { Title = "T", Exe = "notes.txt" }, ".exe, .bat or .cmd");
        Bad(new() { Title = "T", Exe = "missing.exe" }, "isn't in the server folder");
        Bad(new() { Title = "T" }, "Pick the program", needExe: true);
        Bad(new() { Title = "Say \"hi\"" }, "64 characters");
        Bad(new() { Title = "T", Args = "a\nb" }, "one line");
        Bad(new() { Title = "T", Ports = [new() { Offset = 0 }, new() { Offset = 0 }] }, "listed twice");
        Bad(new() { Title = "T", Ports = [new() { Offset = 0, Proto = "sctp" }] }, "UDP or TCP");
        Bad(new() { Title = "T", Ports = Enumerable.Range(0, 9).Select(i => new CustomPort { Offset = i }).ToList() }, "up to 8");
    }
#endif

#if !LINUX // a server for a game's Windows program: only offered on Windows (Games.RunsHere)
    [Fact]
    public void ProgramsListTheServerFirstAndSkipInstallers()
    {
        Touch("unins000.exe");
        Touch("Game.exe");
        Touch("bin\\DedicatedServer.exe");
        Touch("start.bat");
        Touch("readme.txt");
        Touch("redist\\vc_redist.x64.exe");
        Assert.Equal(["start.bat", "bin\\DedicatedServer.exe", "Game.exe"], CustomServers.Programs(_dir));
        Assert.Empty(CustomServers.Programs(Path.Combine(_dir, "nope")));
    }
#endif

    [Fact]
    public async Task CreatesAnEmptyCustomServer()
    {
        var dir = await Creator.CreateCustomAsync(new("Zomboid", 16261, null, 8, "empty", 0, null,
            new CustomServer { Title = "Project Zomboid", SaveDir = "Saves", Ports = [new(), new() { Offset = 1 }] }), new Progress<string>());
        try
        {
            var c = ServerConfig.Load(dir);
            Assert.Equal(Games.Custom, c.Game);
            Assert.Equal("Project Zomboid", c.Custom!.Title);
            Assert.Equal("", c.Custom.Exe);
            Assert.Equal(12, c.BackupEveryHours); // it has a save folder
            Assert.Equal([(16261, "udp", "game"), (16262, "udp", "game")], Games.For(c).PortsFor(c.GamePort));
        }
        finally { Directory.Delete(dir, true); }
    }

#if !LINUX // a server for a game's Windows program: only offered on Windows (Games.RunsHere)
    [Fact]
    public async Task CopiesAFolderAndPicksItsServerProgram()
    {
        Touch("srv\\ServerStart.exe");
        Touch("srv\\Data\\world.dat");
        var dir = await Creator.CreateCustomAsync(new("Mine", 30000, null, 4, "folder", 0, _dir, new CustomServer { Title = "My game" }), new Progress<string>());
        try
        {
            var c = ServerConfig.Load(dir);
            Assert.Equal("srv\\ServerStart.exe", c.Custom!.Exe);
            Assert.True(File.Exists(Path.Combine(dir, "srv", "Data", "world.dat")));
            Assert.Equal(0, c.BackupEveryHours); // no save folder yet: nothing to back up
        }
        finally { Directory.Delete(dir, true); }
    }
#endif

    [Theory]
    [InlineData("steam", 0, null, "Steam app ID")]
    [InlineData("folder", 0, "Z:\\nowhere-hostpilot", "doesn't exist")]
    [InlineData("disk", 0, null, "where the server's files come from")]
    public async Task RefusesCustomServersItCantMake(string source, int appId, string? folder, string why)
    {
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Creator.CreateCustomAsync(new("X", 30000, null, 4, source, appId, folder, new CustomServer { Title = "X" }), new Progress<string>()));
        Assert.Contains(why, e.Message);
    }

    [Fact]
    public void BotFolderHasToBeTheBotsOwn()
    {
        Assert.Contains("full path", Assert.Throws<InvalidOperationException>(() => Setup.UseBotFolder("run-bot")).Message);
        Assert.Contains("launch.args", Assert.Throws<InvalidOperationException>(() => Setup.UseBotFolder(_dir)).Message);
    }
}

[Collection("Ollama")]
public class LocalAiTests
{
    [Fact]
    public void ReadsOllamasDownloadProgress()
    {
        var (status, pct, error) = LocalAi.ReadPullLine("""{"status":"pulling abc","total":200,"completed":100}""");
        Assert.Equal("pulling abc", status);
        Assert.Equal((long?)50, pct);
        Assert.Null(error);
        (status, pct, error) = LocalAi.ReadPullLine("""{"status":"success"}""");
        Assert.Equal("success", status);
        Assert.Null(pct);
        (_, _, error) = LocalAi.ReadPullLine("""{"error":"pull model manifest: file does not exist"}""");
        Assert.Equal("pull model manifest: file does not exist", error);
        Assert.Null(LocalAi.ReadPullLine("garbage").Status);
    }

    [Theory]
    [InlineData("qwen2.5:1.5b", true)]
    [InlineData("llama3.2", true)]
    [InlineData("library/mistral:7b-instruct", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("x; rm -rf", false)]
    [InlineData("-flag", false)]
    public void KnowsAModelNameWhenItSeesOne(string name, bool valid) => Assert.Equal(valid, LocalAi.ValidModel(name));

    /// <summary>A fake Ollama that answers by path and keeps the body of each POST.</summary>
    static (string url, List<string> posts, Action stop) Fake(Dictionary<string, string> routes)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var posts = new List<string>();
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                using var c = await l.AcceptTcpClientAsync(cts.Token);
                var s = c.GetStream();
                var buf = new byte[65536];
                var got = new StringBuilder();
                while (true)
                {
                    var n = await s.ReadAsync(buf, cts.Token);
                    if (n == 0) break;
                    got.Append(Encoding.UTF8.GetString(buf, 0, n));
                    var text = got.ToString();
                    var split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (split < 0) continue;
                    var len = System.Text.RegularExpressions.Regex.Match(text[..split], @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
                    if (Encoding.UTF8.GetByteCount(text[(split + 4)..]) >= len) break;
                }
                var all = got.ToString();
                var path = all.Split(' ')[1];
                if (all.StartsWith("POST")) lock (posts) posts.Add(all.Split("\r\n\r\n", 2)[1]);
                var body = Encoding.UTF8.GetBytes(routes.GetValueOrDefault(path, """{"error":"not found"}"""));
                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), cts.Token);
                await s.WriteAsync(body, cts.Token);
            }
        });
        return ($"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}", posts, () => { cts.Cancel(); l.Stop(); });
    }

    sealed class Said : List<string>, IProgress<string> { public void Report(string value) => Add(value); }

    [Fact]
    public async Task ShowsADownloadThatCreepsUpward()
    {
        var (url, _, stop) = Fake(new()
        {
            ["/api/version"] = """{"version":"0.5.1"}""",
            ["/api/tags"] = """{"models":[]}""",
            ["/api/pull"] = string.Join("\n", Enumerable.Range(0, 101).Select(i => $$"""{"status":"pulling abc","total":100,"completed":{{i}}}""")) + "\n" + """{"status":"success"}""",
        });
        var old = ScriptAi.BaseUrl;
        ScriptAi.BaseUrl = url;
        try
        {
            var log = new Said();
            await LocalAi.PullAsync("qwen2.5:1.5b", log);
            Assert.Equal(Enumerable.Range(0, 21).Select(i => $"  {i * 5}%"), log.Where(l => l.EndsWith('%')));
        }
        finally
        {
            ScriptAi.BaseUrl = old;
            stop();
        }
    }

    [Fact]
    public async Task AssistantAnswersWithTheFreeAiOnThisPc()
    {
        var (url, posts, stop) = Fake(new()
        {
            ["/api/version"] = """{"version":"0.5.1"}""",
            ["/api/tags"] = """{"models":[{"name":"qwen2.5:1.5b","size":1048576},{"name":"llama3.2:latest","size":1048576}]}""",
            ["/api/ps"] = """{"models":[]}""",
            ["/api/chat"] = """{"message":{"role":"assistant","content":" Open UDP 16261 and 16262. "}}""",
        });
        var old = ScriptAi.BaseUrl;
        ScriptAi.BaseUrl = url;
        try
        {
            var status = await LocalAi.StatusAsync();
            Assert.True(status.Running && status.Installed);
            Assert.Equal("0.5.1", status.Version);
            Assert.True(LocalAi.Has(status, "llama3.2")); // ":latest" is the same model
            Assert.False(LocalAi.Has(status, "qwen2.5:3b"));

            Assistant.Model = LocalAi.AssistantDefault;
            var reply = (await Assistant.AskAsync([new("user", "Which ports does Project Zomboid need?")], null, false)).Reply;
            Assert.Equal("Open UDP 16261 and 16262.", reply);
            var sent = JsonNode.Parse(posts.Single())!;
            Assert.Equal("qwen2.5:1.5b", (string?)sent["model"]);
            Assert.False((bool?)sent["stream"] ?? true);
            Assert.Equal("system", (string?)sent["messages"]![0]!["role"]);
            Assert.Contains("HostPilot", (string?)sent["messages"]![0]!["content"]);
            Assert.Equal("Which ports does Project Zomboid need?", (string?)sent["messages"]![1]!["content"]);

            Assistant.Model = "qwen2.5:3b";
            Assert.Contains("isn't downloaded yet", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Assistant.AskAsync([new("user", "hi")], null, false))).Message);
            Assert.Contains("Ask something", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Assistant.AskAsync([], null, false))).Message);
            Assert.Throws<InvalidOperationException>(() => Assistant.Model = "not a model!");
        }
        finally
        {
            Assistant.Model = LocalAi.AssistantDefault;
            ScriptAi.BaseUrl = old;
            stop();
        }
    }
}

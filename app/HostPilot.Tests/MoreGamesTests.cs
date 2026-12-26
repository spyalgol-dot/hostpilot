using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Terraria, Project Zomboid and Rust: what HostPilot writes for them and how it talks to their consoles.</summary>
public sealed class MoreGamesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-games-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    GameSetup Setup(string name = "Our server", int port = 7777, string? password = "let me in", int players = 12) =>
        new(_dir, name, port, password, players, 8099) { Secret = "s3cret", RamMb = 6144 };

    ServerInstance Server(string game, Action<ServerConfig>? set = null)
    {
        var c = new ServerConfig { Name = "Ours", Game = game, GamePort = 7777 };
        set?.Invoke(c);
        c.Save(_dir);
        return new ServerInstance(_dir, new Hub());
    }

    [Fact]
    public void PicksTheNewestTerraria()
    {
        Assert.Equal("terraria-server-1462.zip", Terraria.Newest("""["terraria-server-1449.zip","terraria-server-1462.zip","MobileTerrariaServer.zip","terraria-server-1353.zip"]"""));
        Assert.Null(Terraria.Newest("<html>busy</html>"));
        Assert.Equal("1.4.6.2", Terraria.Version("terraria-server-1462.zip"));
    }

    [Fact]
    public void TakesOnlyTheWindowsServerOutOfTheZip()
    {
        var zip = Path.Combine(_dir, "t.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var name in new[] { "1462/Linux/TerrariaServer", "1462/Windows/TerrariaServer.exe", "1462/Windows/Content/a.txt", "1462/Mac/x" })
                using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(name);
        var into = Path.Combine(_dir, "server");
        Terraria.Unpack(zip, into);
        Assert.Equal(["Content/a.txt", "TerrariaServer.exe"], Directory.GetFiles(into, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(into, f).Replace('\\', '/')).Order(StringComparer.Ordinal));

        var bad = Path.Combine(_dir, "bad.zip");
        using (var z = ZipFile.Open(bad, ZipArchiveMode.Create))
            foreach (var name in new[] { "1/Windows/TerrariaServer.exe", "1/Windows/../../../out.txt" })
                using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(name);
        Assert.Throws<InvalidDataException>(() => Terraria.Unpack(bad, Path.Combine(_dir, "a", "b")));
        Assert.False(File.Exists(Path.Combine(_dir, "out.txt")));
    }

    [Fact]
    public void SaysWhatTerrariaIsMissing()
    {
        var ours = typeof(Terraria).Assembly.Location;
        Assert.Contains("System.Runtime", Terraria.Uses(ours));
        var home = Directory.CreateDirectory(Path.Combine(_dir, "server")).FullName;
        Assert.Null(Terraria.Missing(_dir, _dir)); // nothing downloaded yet
        File.WriteAllText(Path.Combine(home, "TerrariaServer.exe"), "MZ not a program");
        Assert.Empty(Terraria.Uses(Path.Combine(home, "TerrariaServer.exe")));
        Assert.Null(Terraria.Missing(_dir, _dir));
        File.Copy(ours, Path.Combine(home, "TerrariaServer.exe"), true); // doesn't use XNA
        Assert.Null(Terraria.Missing(_dir, _dir));
        Assert.StartsWith("https://www.microsoft.com/", Terraria.Xna.Url);
    }

    [Fact]
    public void TerrariaSettingsKeepWhatTheHostChanged()
    {
        var path = Path.Combine(_dir, Terraria.ConfigFile);
        Terraria.Prepare(Setup());
        var lines = File.ReadAllLines(path);
        Assert.Contains("port=7777", lines);
        Assert.Contains("maxplayers=12", lines);
        Assert.Contains("password=let me in", lines);
        Assert.Contains("worldname=Our server", lines);
        Assert.Contains($"world={Path.Combine(_dir, "worlds", "world.wld")}", lines);
        File.WriteAllLines(path, lines.Select(l => l == "autocreate=2" ? "autocreate=3" : l).Append("npcstream=60"));
        Terraria.Prepare(Setup(port: 7800, password: null));
        lines = File.ReadAllLines(path);
        Assert.Contains("autocreate=3", lines);
        Assert.Contains("npcstream=60", lines);
        Assert.Contains("port=7800", lines);
        Assert.Contains("password=", lines);
        Assert.Single(lines.Where(l => l.StartsWith("password=")));
        Assert.Single(lines.Where(l => l.StartsWith("world=")));
    }

    const string Bat = """
        @setlocal enableextensions
        @cd /d "%~dp0"
        SET _JAVA_OPTIONS=
        SET PZ_CLASSPATH=java/commons.jar;java/zombie.jar;java/
        REM ".\jre64\bin\java.exe" -cp old zombie.network.GameServer
        ".\jre64\bin\java.exe" -Djava.awt.headless=true -Dzomboid.steam=1 -XX:+UseZGC -Xms16g -Xmx16g "-Djava.library.path=natives/;natives/win64/;." -cp %PZ_CLASSPATH% zombie.network.GameServer -statistic 0 %1 %2
        PAUSE
        """;

    [Fact]
    public void StartsZomboidTheWayItsOwnFileDoes()
    {
        Assert.Throws<InvalidOperationException>(() => Zomboid.Args(Setup()).ToList());
        File.WriteAllText(Path.Combine(_dir, "StartServer64.bat"), Bat.ReplaceLineEndings("\r\n"));
        Assert.Equal(
            ["-Xms1024m", "-Xmx6144m", "-Djava.awt.headless=true", "-Dzomboid.steam=1", "-XX:+UseZGC", "-Djava.library.path=natives/;natives/win64/;.", "-cp", "java/commons.jar;java/zombie.jar;java/",
             "zombie.network.GameServer", "-statistic", "0", $"-cachedir={Path.Combine(_dir, "Zomboid")}", "-servername", "hostpilot", "-adminpassword", "s3cret"],
            Games.Get("zomboid").Args(Setup()));
        Assert.Null(Zomboid.Read("echo nothing here"));
        Assert.Null(Zomboid.Read("java.exe zombie.network.GameServer")); // no class path: not a line HostPilot understands
    }

    [Fact]
    public void ZomboidSettingsLeaveTheRestAlone()
    {
        var path = Path.Combine(_dir, "Zomboid", "Server", "hostpilot.ini");
        Zomboid.Prepare(Setup(port: 16300));
        Assert.Contains("DefaultPort=16300", File.ReadAllLines(path));
        File.WriteAllText(path, "# Players can hurt each other\nPVP=false\nMaxPlayers=32\nRCONPort=27015\nPassword=old\n");
        Zomboid.Prepare(Setup(port: 16300));
        var lines = File.ReadAllLines(path);
        Assert.Equal(["# Players can hurt each other", "PVP=false", "MaxPlayers=12", "RCONPort=8099", "Password=let me in", "PublicName=Our server", "DefaultPort=16300", "UDPPort=16301", "RCONPassword=s3cret"], lines);
    }

    [Fact]
    public void RustListensForCommandsOnThisPcOnly()
    {
        var rust = Games.Get("rust");
        var args = rust.Args(Setup(name: "-batchmode", port: 28015)).ToList();
        Assert.Equal("batchmode", args[args.IndexOf("+server.hostname") + 1]); // a name can't pass for a setting
        Assert.Equal("127.0.0.1", args[args.IndexOf("+rcon.ip") + 1]);
        Assert.Equal("8099", args[args.IndexOf("+rcon.port") + 1]);
        rust.Prepare!(Setup());
        var cfg = Path.Combine(_dir, "server", "hostpilot", "cfg", "server.cfg");
        var first = File.ReadAllText(cfg);
        Assert.Matches(@"server\.worldsize 3000\nserver\.seed [1-9]\d*\n", first);
        rust.Prepare!(Setup());
        Assert.Equal(first, File.ReadAllText(cfg)); // the same world every time
    }

    [Fact]
    public void TheConsolesPasswordStaysOutOfTheLog()
    {
        var s = Server("rust", c => c.ConsoleSecret = "0123456789abcdef");
        s.AppendLog(["COMMAND LINE ARGUMENTS: +rcon.password 0123456789abcdef", "Loading"]);
        Assert.Equal(["COMMAND LINE ARGUMENTS: +rcon.password ***", "Loading"], s.Log().TakeLast(2));
        Assert.DoesNotContain("0123456789abcdef", System.Text.Json.JsonSerializer.Serialize(s.Summary()));
    }

    [Fact]
    public void OnlyGamesWithAConsoleTakeCommands()
    {
        Assert.Equal(["7dtd", "rust", "terraria", "zomboid"], Games.All.Where(g => g.Talk != GameTalk.None).Select(g => g.Id).Order(StringComparer.Ordinal));
        Assert.All(Games.All.Where(g => g.Talk != GameTalk.None), g => Assert.NotEmpty(g.StopWith));
        Assert.All(Games.All.Where(g => g.Id is not ("minecraft" or "custom" or "lobby")), g => Assert.True(g.CanUpdate));
    }

    [Fact]
    public void FindsTheProgramsUnderAnother()
    {
        (int, int)[] all = [(10, 1), (11, 10), (12, 11), (13, 2), (1, 10)]; // 1 and 10 point at each other: numbers get used again
        Assert.Equal([11, 1, 12], ProcessTree.Under(10, all));
        Assert.Empty(ProcessTree.Under(99, all));
    }

    [Fact]
    public async Task AsksRustOverItsWebConsole()
    {
        using var rust = new FakeRust("s3cret");
        Assert.Equal("hostname: Ours", await GameConsole.SendAsync(GameTalk.WebRcon, rust.Port, "s3cret", 0, "status"));
        Assert.Equal("", await GameConsole.SendAsync(GameTalk.WebRcon, rust.Port, "s3cret", 0, "quit")); // it hangs up instead of answering
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => GameConsole.SendAsync(GameTalk.WebRcon, rust.Port, "wrong", 0, "status"));
        Assert.Contains("isn't ready", refused.Message);
        Assert.Equal(["status", "quit"], rust.Heard);
        await Assert.ThrowsAsync<InvalidOperationException>(() => GameConsole.SendAsync(GameTalk.WebRcon, rust.Port, "s3cret", 0, "say a\nquit"));
    }

    [Fact]
    public async Task AConsoleThatIsNotUpYetSaysSo()
    {
        var port = Net.FreePort(28900);
        foreach (var talk in new[] { GameTalk.Rcon, GameTalk.WebRcon, GameTalk.Telnet })
            Assert.Contains("isn't ready", (await Assert.ThrowsAsync<InvalidOperationException>(() => GameConsole.SendAsync(talk, port, "x", 0, "status"))).Message);
    }

    /// <summary>Rust's web console: the password is the address, and its log comes down the same line as the answers.</summary>
    sealed class FakeRust : IDisposable
    {
        readonly TcpListener _tcp = new(IPAddress.Loopback, 0);
        readonly string _password;
        public List<string> Heard { get; } = [];
        public int Port => ((IPEndPoint)_tcp.LocalEndpoint).Port;

        public FakeRust(string password)
        {
            _password = password;
            _tcp.Start();
            _ = Task.Run(async () =>
            {
                try { while (true) await ServeAsync(await _tcp.AcceptTcpClientAsync()); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            });
        }

        async Task ServeAsync(TcpClient c)
        {
            using var _ = c;
            var net = c.GetStream();
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n")) head.Append((char)(await net.ReadAsync(one) == 0 ? throw new IOException() : one[0]));
            if (!head.ToString().StartsWith($"GET /{_password} "))
            {
                await net.WriteAsync("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
                return;
            }
            var key = head.ToString().Split("\r\n").First(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)).Split(": ")[1];
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await net.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
            using var ws = WebSocket.CreateFromStream(net, new WebSocketCreationOptions { IsServer = true });
            var buf = new byte[4096];
            var r = await ws.ReceiveAsync(buf, default);
            var ask = JsonNode.Parse(Encoding.UTF8.GetString(buf, 0, r.Count))!;
            Heard.Add((string)ask["Message"]!);
            if ((string)ask["Message"]! == "quit") return;
            Task Say(int id, string text) => ws.SendAsync(Encoding.UTF8.GetBytes(new JsonObject { ["Message"] = text, ["Identifier"] = id, ["Type"] = "Generic" }.ToJsonString()), WebSocketMessageType.Text, true, default);
            await Say(0, "[CHAT] someone: hi");
            await ws.SendAsync("not json"u8.ToArray(), WebSocketMessageType.Text, true, default);
            await Say((int)ask["Identifier"]!, "hostname: Ours\n");
            await ws.ReceiveAsync(buf, default).ContinueWith(_ => { });
        }

        public void Dispose() => _tcp.Stop();
    }
}

/// <summary>
/// The three games for real, on Windows with the internet: downloads the server, starts it with HostPilot's settings,
/// types a command, stops it and looks for the save. Run by the "games" workflow, one game at a time.
/// </summary>
public class LiveGameTests
{
    [LiveTheory]
    [InlineData("terraria", "playing", "worlds/world.wld")]
    [InlineData("zomboid", "players", "Zomboid/Saves/Multiplayer/hostpilot")]
    [InlineData("rust", "status", "server/hostpilot")]
    public async Task InstallsStartsAnswersAndSaves(string game, string command, string saved)
    {
        var log = new Progress<string>(Console.WriteLine);
        var def = Games.Get(game);
        var dir = await Creator.CreateGameAsync(new GameCreateRequest(game, "Live test", def.DefaultPort, def.NoPassword ? null : "hunter22", 8), log);
        if (game == "rust")
        {
            def.Prepare!(new GameSetup(dir, "x", 1, null, 1, 1));
            var cfg = Path.Combine(dir, "server", "hostpilot", "cfg", "server.cfg");
            File.WriteAllText(cfg, File.ReadAllText(cfg).Replace("3000", "1000")); // the smallest map: this machine is small
        }
        var s = new ServerInstance(dir, new Hub());
        if (def.Missing(dir) is { } part)
        {
            // This machine lacks a part that comes with terms of its own, which are the host's to accept: check that HostPilot says so.
            Console.WriteLine($"Not started, {part.Name} isn't here. It asks for: {string.Join(", ", Terraria.Uses(Path.Combine(dir, def.Exe.Replace('\\', Path.DirectorySeparatorChar))))}");
            await s.StartAsync();
            Assert.False(s.IsRunning);
            Assert.Equal(part.Why, s.Error);
            return;
        }
        var began = DateTime.UtcNow;
        await s.StartAsync();
        string Log() => string.Join('\n', s.Log().TakeLast(120));
        while (!s.Log().Any(l => l.Contains(def.ReadyText!)))
        {
            Assert.True(s.IsRunning, $"{def.Name} stopped:\n{s.Error}\n{Log()}");
            Assert.True(DateTime.UtcNow - began < TimeSpan.FromMinutes(20), $"{def.Name} never said it's ready:\n{Log()}");
            await Task.Delay(1000);
        }
        Console.WriteLine($"{def.Name} was ready after {(DateTime.UtcNow - began).TotalSeconds:0} s");
        await Task.Delay(3000);
        Assert.Equal(ServerState.Running, s.State);
        s.Sample();
        Console.WriteLine($"It uses {s.RamMb} MB");
        Assert.True(s.RamMb > 50, "That's not the game's own memory use");
        var lines = s.Log().Count;
        var answer = await s.SendAsync(command);
        await Task.Delay(3000);
        Console.WriteLine($"> {command}\n{answer}\n{string.Join('\n', s.Log().Skip(lines))}");
        Assert.True(answer.Length > 0 || s.Log().Count > lines, $"No answer to {command}:\n{Log()}");
        var stopping = DateTime.UtcNow;
        await s.StopAsync();
        Assert.False(s.Log().Any(l => l.Contains("killing it")), $"It had to be killed:\n{Log()}");
        Assert.Equal(ServerState.Stopped, s.State);
        Console.WriteLine($"It stopped after {(DateTime.UtcNow - stopping).TotalSeconds:0} s");
        var save = Path.Combine(dir, saved);
        Assert.True(File.Exists(save) || Directory.Exists(save) && (game != "rust" || Directory.GetFiles(save, "*.sav").Length > 0), $"No save at {saved}:\n{Log()}");
        await Creator.UpdateGameAsync(s, log); // what the Update button does
    }
}

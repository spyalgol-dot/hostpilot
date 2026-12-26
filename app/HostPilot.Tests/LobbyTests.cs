using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>One address for several servers.</summary>
public sealed class LobbyTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-lobby-").FullName;
    readonly Dictionary<string, ServerInstance> _all = [];
    readonly Progress<string> _log = new();

    public void Dispose()
    {
        // Windows can keep a stopped program's log open for a moment longer.
        for (var tries = 0; ; tries++)
            try { Directory.Delete(_root, true); return; }
            catch (IOException) when (tries < 40) { Thread.Sleep(250); }
    }

    ServerInstance Server(string name, string loader = "paper", string props = "online-mode=true\nserver-port=25570\n", Action<ServerConfig>? set = null)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        if (loader.Length > 0) File.WriteAllText(Path.Combine(dir, "server.properties"), props);
        var c = new ServerConfig { Name = name, McVersion = "1.21.4", Loader = loader };
        set?.Invoke(c);
        c.Save(dir);
        var s = new ServerInstance(dir, new Hub()) { Sibling = id => _all.GetValueOrDefault(id) };
        return _all[s.Id] = s;
    }

    ServerInstance TheLobby() => Server("Hub", "", set: c => (c.Game, c.GamePort, c.MaxPlayers) = (Games.Lobby, 25565, 50));

    static string Read(ServerInstance s, params string[] path) => File.ReadAllText(Path.Combine([s.Dir, .. path]));

    [Fact]
    public async Task AServerGoesInAndComesOutAsItWas()
    {
        var lobby = TheLobby();
        var (a, b) = (Server("Survival", props: "online-mode=true\nserver-port=25570\nserver-ip=192.168.1.5\n"), Server("Creative", "purpur", "server-port=25571\n"));
        await Lobby.SetAsync(lobby, [b.Id, a.Id], _log);

        Assert.Equal("Creative, Survival", string.Join(", ", Lobby.Servers(lobby).Select(s => s.Config.Name)));
        Assert.Equal(("false", "127.0.0.1"), (a.Props().Get("online-mode"), a.Props().Get("server-ip")));
        Assert.False(a.Cracked); // the lobby checks accounts
        var secret = Read(lobby, "forwarding.secret");
        Assert.Equal($"proxies:\n  velocity:\n    secret: '{secret}'\n    online-mode: true\n    enabled: true\n", Read(a, "config", "paper-global.yml"));
        Assert.Equal(40, secret.Length);
        Assert.Contains("already in", Lobby.Unfit(a, "another"));
        Assert.Null(Lobby.Unfit(a, lobby.Id));

        await Lobby.SetAsync(lobby, [b.Id], _log);
        Assert.Equal(("true", "192.168.1.5", (string?)null), (a.Props().Get("online-mode"), a.Props().Get("server-ip"), a.Config.Lobby));
        Assert.Contains("enabled: false", Read(a, "config", "paper-global.yml"));
        Assert.DoesNotContain(secret, Read(a, "config", "paper-global.yml"));

        Lobby.Forget(lobby); // it's being deleted
        Assert.Equal(("true", (string?)null), (b.Props().Get("online-mode"), b.Config.Lobby));
    }

    [Fact]
    public async Task AStartPutsRightWhatWasChangedByHand()
    {
        var lobby = TheLobby();
        var a = Server("Survival");
        await Lobby.SetAsync(lobby, [a.Id], _log);
        File.WriteAllText(Path.Combine(a.Dir, "server.properties"), "online-mode=false\nserver-ip=\nserver-port=25570\n");
        File.WriteAllText(Path.Combine(a.Dir, "config", "paper-global.yml"), "proxies:\n  velocity:\n    enabled: false\n");
        await Lobby.PrepareServerAsync(a, _log);
        Assert.Equal("127.0.0.1", a.Props().Get("server-ip"));
        Assert.Contains("enabled: true", Read(a, "config", "paper-global.yml"));

        // Without the lobby nobody checks accounts any more, so the server does that itself again.
        _all.Remove(lobby.Id);
        await Lobby.PrepareServerAsync(a, _log);
        Assert.Equal(("true", "", (string?)null), (a.Props().Get("online-mode"), a.Props().Get("server-ip"), a.Config.Lobby));
    }

    [Fact]
    public async Task OnlyServersThatCanBeBehindItGetIn()
    {
        var lobby = TheLobby();
        var (ok, cracked) = (Server("Fine"), Server("Open", props: "online-mode=false\n"));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Lobby.SetAsync(lobby, [ok.Id, cracked.Id], _log));
        Assert.Contains("TLauncher", e.Message);
        Assert.Null(ok.Config.Lobby); // all or nothing
        Assert.Equal("true", ok.Props().Get("online-mode"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Lobby.SetAsync(lobby, ["gone"], _log));
        Assert.NotNull(Lobby.Unfit(lobby));
        Assert.NotNull(Lobby.Unfit(Server("Phones", set: c => c.ExtraPorts["bedrock"] = 19132)));
    }

    [Theory]
    [InlineData("paper", "1.12.2", false)]
    [InlineData("paper", "1.13", true)]
    [InlineData("fabric", "1.21.4", true)]
    [InlineData("vanilla", "1.21.4", false)]
    [InlineData("forge", "1.20.1", false)]
    [InlineData("neoforge", "1.21.1", true)]
    [InlineData("paper", "", false)]
    public void KnowsWhichKindsWork(string loader, string mc, bool fits) => Assert.Equal(fits, Lobby.Unfit(loader, mc) == null);

    [Fact]
    public void PlayersTypePlainNames()
    {
        Assert.Equal(["survival-smp", "cafe", "server", "server-2", "try-server", "survival-smp-2"],
            Lobby.Commands(["Survival SMP!", "Café", "Миру", "✨", "Try", "survival_smp"]));
    }

    [Fact]
    public void WritesTheLobbysSettings()
    {
        var t = Lobby.Toml("Sam's <red>\"Hub\"\\", 25565, 50, false, [("survival", 25570), ("creative", 25571)]);
        Assert.Contains("motd = \"Sam", t);
        Assert.DoesNotContain("<", t);
        Assert.Contains("bind = \"0.0.0.0:25565\"", t);
        Assert.Contains("online-mode = true", t);
        Assert.Contains("player-info-forwarding-mode = \"modern\"", t);
        Assert.Contains("[servers]\nsurvival = \"127.0.0.1:25570\"\ncreative = \"127.0.0.1:25571\"\ntry = [\"survival\", \"creative\"]\n", t);
        Assert.Contains("announce-forge = true", Lobby.Toml("x", 1, 1, true, []));
    }

    [Theory]
    [InlineData("", "a:\n  b:\n    c: 1\n")]
    [InlineData("x: 1\n", "x: 1\na:\n  b:\n    c: 1\n")]
    [InlineData("a:\n    z: 2\n    b:\n        # why\n        c: 0\n        d: 3\ny: 9\n", "a:\n    z: 2\n    b:\n        # why\n        c: 1\n        d: 3\ny: 9\n")]
    [InlineData("a:\n  b:\n    d: 3\ne:\n  c: 5\n", "a:\n  b:\n    c: 1\n    d: 3\ne:\n  c: 5\n")]
    [InlineData("# top\r\na:\r\n  c: 7\r\n", "# top\r\na:\r\n  b:\r\n    c: 1\r\n  c: 7\r\n")]
    [InlineData("a:\n  b: {}\n", "a:\n  b:\n    c: 1\n")]
    public void ChangesOneNestedLine(string before, string after) => Assert.Equal(after, Lobby.SetYaml(before, ["a", "b", "c"], "1"));

    [Fact]
    public async Task FriendsGetTheLobbysAddress()
    {
        var lobby = TheLobby();
        var (a, b) = (Server("Survival"), Server("Creative"));
        await Lobby.SetAsync(lobby, [a.Id, b.Id], _log);
        Assert.Same(lobby, Invite.Door(b));
        var alone = Server("Alone");
        Assert.Same(alone, Invite.Door(alone));
        var facts = new Invite.Facts("Hub", Games.Minecraft, "Minecraft", "tailscale", "100.64.0.1") { Mc = "1.21.4", Others = [("Creative", "creative")] };
        Assert.Contains(Invite.Steps(facts), s => s.Text.Contains("/server creative for Creative"));
    }

    /// <summary>The real lobby program starts with the settings HostPilot writes, and answers Minecraft's server list.</summary>
    [LiveFact]
    public async Task TheRealLobbyStartsAndAnswers()
    {
        var log = new Progress<string>(Console.WriteLine);
        var port = Net.FreePort(25900);
        var lobby = Server("Hub", "", set: c => (c.Game, c.GamePort, c.MaxPlayers, c.RamMb) = (Games.Lobby, port, 37, 512));
        var behind = Server("Survival", props: $"online-mode=true\nserver-port={port + 1}\n");
        await Lobby.InstallAsync(lobby.Dir, log);
        await Lobby.SetAsync(lobby, [behind.Id], log);
        await Lobby.PrepareAsync(lobby, log);
        var wrote = Read(lobby, "velocity.toml");
        var psi = new ProcessStartInfo(lobby.Config.JavaPath!) { WorkingDirectory = lobby.Dir, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var a in lobby.Game.Args(new("", "", 0, null, 0, 0))) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        try
        {
            var text = new StringBuilder();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            while (!text.ToString().Contains(lobby.Game.ReadyText!))
                text.AppendLine(await p.StandardOutput.ReadLineAsync(limit.Token) ?? throw new Exception($"The lobby stopped:\n{text}"));
            Assert.DoesNotContain("ERROR", text.ToString());
            Assert.True(File.Exists(Path.Combine(lobby.Dir, lobby.Game.LogFile!.Replace('\\', Path.DirectorySeparatorChar))));
            var status = JsonNode.Parse(await StatusAsync(port))!;
            Assert.Equal(37, (int)status["players"]!["max"]!);
            Assert.Contains("Hub", status["description"]!.ToJsonString());
            // It took the settings as they are. It writes the file again itself, in a style of its own and with what newer versions added.
            var after = Meaning(Read(lobby, "velocity.toml"));
            Console.WriteLine($"The lobby's own version of its settings:\n{string.Join('\n', after)}");
            // Version 2.9 also moves ping-passthrough to a place of its own.
            var lost = Meaning(wrote).Where(l => !l.StartsWith("config-version ") && !l.StartsWith("ping-passthrough ") && !after.Contains(l));
            Assert.Empty(lost);
        }
        finally
        {
            p.Kill(true);
            await p.WaitForExitAsync();
        }
    }

    /// <summary>A settings file as "section.name = value", so the same settings in another style read the same.</summary>
    static HashSet<string> Meaning(string toml)
    {
        var (section, all) = ("", new HashSet<string>());
        foreach (var line in toml.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#'))
            if (line[0] == '[' && line[^1] == ']') section = line[1..^1] + ".";
            else all.Add(section + string.Join(" = ", line.Split('=', 2, StringSplitOptions.TrimEntries)));
        return all;
    }

    [Fact]
    public void TheSameSettingsInAnotherStyleReadTheSame()
    {
        var one = Meaning("# Ours\nmotd = \"a=b\"\n[servers]\nsurvival = \"1\"\ntry = [\"survival\"]\n\n[forced-hosts]\n\n[query]\nenabled = false\n");
        Assert.Equal(["motd = \"a=b\"", "query.enabled = false", "servers.survival = \"1\"", "servers.try = [\"survival\"]"], one.Order(StringComparer.Ordinal));
        Assert.True(one.IsSubsetOf(Meaning("motd=\"a=b\"\r\nforced-hosts = {}\r\n[servers]\r\n\tsurvival = \"1\"\r\n\ttry = [\"survival\"]\r\n[query]\r\n\tenabled = false\r\n")));
        Assert.DoesNotContain("query.enabled = false", Meaning("enabled = false"));
    }

    /// <summary>Asks like the game's own server list does.</summary>
    static async Task<string> StatusAsync(int port)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        var net = tcp.GetStream();
        byte[] host = Encoding.UTF8.GetBytes("127.0.0.1");
        byte[] hello = [0x00, 0x81, 0x06, (byte)host.Length, .. host, (byte)(port >> 8), (byte)port, 0x01]; // protocol 769, next: status
        await net.WriteAsync(new byte[] { (byte)hello.Length }.Concat(hello).Concat(new byte[] { 1, 0 }).ToArray());
        int VarInt()
        {
            var (v, shift) = (0, 0);
            for (; ; shift += 7)
            {
                var b = net.ReadByte();
                if (b < 0) throw new IOException("It hung up.");
                v |= (b & 0x7f) << shift;
                if ((b & 0x80) == 0) return v;
            }
        }
        VarInt();
        VarInt();
        var json = new byte[VarInt()];
        await net.ReadExactlyAsync(json);
        return Encoding.UTF8.GetString(json);
    }

    /// <summary>The mods that let a Fabric or NeoForge server take players from the lobby are still there, and HostPilot knows them when it sees them.</summary>
    [LiveTheory]
    [InlineData("fabric", "1.21.4")]
    [InlineData("neoforge", "1.21.1")]
    public async Task ModdedServersGetInAndOut(string loader, string mc)
    {
        var lobby = TheLobby();
        var s = Server("Modded", loader, set: c => c.McVersion = mc);
        await Lobby.SetAsync(lobby, [s.Id], new Progress<string>(Console.WriteLine));
        Assert.NotEmpty(Mods.List(s));
        Assert.Equal(loader == "fabric", Lobby.Env(s).ContainsKey("FABRIC_PROXY_SECRET"));
        await Lobby.PrepareServerAsync(s, _log); // knows it's there: no second one
        var had = Mods.List(s).Count;
        await Lobby.SetAsync(lobby, [], _log);
        Assert.True(Mods.List(s).Count < had, string.Join(", ", Mods.List(s).Select(m => $"{m.Id} {m.Name} {m.File}")));
    }
}

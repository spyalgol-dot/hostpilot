using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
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

public class FilesTests
{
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

    [Fact]
    public async Task JoinsMultiPacketReplies()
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
    }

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
        using var tail = new LogTail(path, l => { lock (got) got.AddRange(l); }, fromEnd: true);
        await Task.Delay(400);
        File.AppendAllText(path, "[10:00:01] second\n");
        await WaitFor(() => got.Contains("[10:00:01] second"));
        // log4j replaces the file on server start; the new one is longer than nothing but starts differently
        File.WriteAllText(path, "[11:22:33] fresh start, a longer first line than before\npartial");
        await WaitFor(() => got.Contains("[11:22:33] fresh start, a longer first line than before"));
        Assert.DoesNotContain("partial", got);
        File.AppendAllText(path, " done\n");
        await WaitFor(() => got.Contains("partial done"));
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

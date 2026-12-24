using System.Net;
using System.Net.Sockets;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>A world going straight from one pretend PC to another, over a real encrypted connection on this machine.</summary>
public sealed class WorldSendTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-send-").FullName;
    readonly List<string> _lines = [];
    readonly IProgress<string> _log;
    readonly ServerInstance _ana;

    sealed class Lines(List<string> to) : IProgress<string> { public void Report(string value) { lock (to) to.Add(value); } }

    public WorldSendTests()
    {
        _log = new Lines(_lines);
        WorldSend.AllowThisPc = true;
        WorldSend.Beat = TimeSpan.FromMilliseconds(100);
        _ana = Pc("ana");
        Write(_ana, "world/level.dat", "the level");
        Write(_ana, "world/empty.dat", "");
        Write(_ana, "world/DIM-1/region/r.0.0.mca", "nether");
        var big = new byte[6 << 20];
        new Random(1).NextBytes(big);
        Directory.CreateDirectory(Path.Combine(_ana.WorldDir, "region"));
        File.WriteAllBytes(Path.Combine(_ana.WorldDir, "region", "r.0.0.mca"), big);
        File.WriteAllBytes(Path.Combine(_ana.WorldDir, "region", "r.0.1.mca"), big); // the same content goes over once
        Write(_ana, "world/trap.exe", "no");
    }

    public void Dispose()
    {
        _ana.Sending?.Dispose();
        WorldSend.AllowThisPc = false;
        Directory.Delete(_root, true);
    }

    ServerInstance Pc(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        new ServerConfig { Name = "Our World", McVersion = "1.21.4" }.Save(dir);
        File.WriteAllText(Path.Combine(dir, "server.properties"), $"level-name=world\nserver-port=25565\ndifficulty={(name == "ana" ? "hard" : "easy")}\nonline-mode=true\nmotd={name}\n");
        return new ServerInstance(dir, new Hub());
    }

    static void Write(ServerInstance s, string file, string text)
    {
        var path = Path.Combine(s.Dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    async Task<WorldSend.CodeText> SendAsync()
    {
        await WorldSend.StartAsync(_ana, "Ana", _log);
        return WorldSend.ReadCode(_ana.Sending!.Now.Code);
    }

    async Task UntilAsync(string state)
    {
        for (var i = 0; _ana.Sending?.Now.State != state; i++)
        {
            Assert.True(i < 400, $"still {_ana.Sending?.Now.State}, not {state}");
            await Task.Delay(25);
        }
    }

    Task<SharedWorld.Version> Get(WorldSend.CodeText code, string name = "Ben") => WorldSend.DownloadAsync(code, name, Path.Combine(_root, "in-" + name), _log, TimeSpan.FromSeconds(20));

    [Fact]
    public async Task AFriendGetsTheWorldAfterAYes()
    {
        var code = await SendAsync();
        Assert.Throws<InvalidOperationException>(() => _ana.Exclusive("anything else")); // it can't start and change the files meanwhile
        var get = Get(code);
        await UntilAsync("asking");
        Assert.Equal("Ben", _ana.Sending!.Now.Who);
        Assert.False(get.IsCompleted);
        _ana.Sending.Decide(true);
        var world = await get;
        await UntilAsync("sent");
        Assert.False(world.Files.ContainsKey("world/trap.exe"));

        var ben = Pc("ben");
        WorldSend.Place(ben, world, Path.Combine(_root, "in-Ben"));
        Assert.Equal("the level", File.ReadAllText(Path.Combine(ben.WorldDir, "level.dat")));
        Assert.Equal("", File.ReadAllText(Path.Combine(ben.WorldDir, "empty.dat")));
        Assert.Equal("nether", File.ReadAllText(Path.Combine(ben.WorldDir, "DIM-1", "region", "r.0.0.mca")));
        Assert.True(File.ReadAllBytes(Path.Combine(_ana.WorldDir, "region", "r.0.1.mca")).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(ben.WorldDir, "region", "r.0.1.mca"))));
        Assert.Equal("hard", ben.Props().Get("difficulty"));
        Assert.Equal("ben", ben.Props().Get("motd")); // only how the world plays comes along
        Assert.False(Directory.Exists(Path.Combine(_root, "in-Ben")));

        _ana.Sending!.Dispose();
        Assert.Null(_ana.Sending);
        _ana.Exclusive("starting again").Dispose();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Get(code, "Late")); // the code died with the window
    }

    [Fact]
    public async Task NoMeansNothingIsSent()
    {
        var code = await SendAsync();
        var get = Get(code);
        await UntilAsync("asking");
        _ana.Sending!.Decide(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => get);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "in-Ben")));
        await UntilAsync("waiting");
    }

    [Fact]
    public async Task AWrongSecretOrAnotherPcGetsNowhere()
    {
        var code = await SendAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Get(code with { K = Convert.ToBase64String(new byte[16]) }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Get(code with { F = Convert.ToBase64String(new byte[32]) })); // someone in between
        Assert.Equal("waiting", _ana.Sending!.Now.State); // the host is never even asked
    }

    [Fact]
    public async Task OneFriendAtATime()
    {
        var code = await SendAsync();
        var ben = Get(code);
        await UntilAsync("asking");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Get(code, "Cy"));
        Assert.Contains("busy", e.Message);
        _ana.Sending!.Decide(true);
        await ben;
        await UntilAsync("sent");
        var cy = Get(code, "Cy");
        await UntilAsync("asking"); // the next friend needs a yes of their own
        _ana.Sending!.Decide(true);
        await cy;
    }

    [Fact]
    public async Task ADropGoesOnWhereItStopped()
    {
        var code = await SendAsync();
        using var cut = new Cutter(IPEndPoint.Parse(code.A[0]), after: 3 << 20);
        var get = Get(code with { A = [cut.Address] });
        await UntilAsync("asking");
        _ana.Sending!.Decide(true);
        var world = await get; // the second connection got the rest, without a second question
        await UntilAsync("sent");
        Assert.Equal(2, cut.Connections);
        foreach (var f in world.Files.Values) Assert.True(File.Exists(Path.Combine(_root, "in-Ben", f.Hash)));
        Assert.Contains(_lines, l => l.Contains("dropped"));
    }

    [Fact]
    public async Task AFileThatChangedOnTheWayIsRefused()
    {
        var code = await SendAsync();
        Write(_ana, "world/level.dat", "the lever"); // same length, other content
        var get = Get(code);
        await UntilAsync("asking");
        _ana.Sending!.Decide(true);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => get);
        Assert.Contains("different", e.Message);
    }

    [Fact]
    public async Task CodesThatLeadToTheInternetAreRefused()
    {
        var code = await SendAsync();
        WorldSend.AllowThisPc = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Get(code with { A = ["8.8.8.8:443", "127.0.0.1:80", "nonsense"] }));
        Assert.True(Connections.IsFriendAddress(IPAddress.Parse("100.101.2.3")));
        Assert.True(Connections.IsFriendAddress(IPAddress.Parse("26.1.2.3")));
        Assert.False(Connections.IsFriendAddress(IPAddress.Parse("100.200.2.3")));
        Assert.Throws<InvalidOperationException>(() => WorldSend.ReadCode("HPSEND1-abc"));
        Assert.Throws<InvalidOperationException>(() => WorldSend.ReadCode("hello"));
    }

    /// <summary>A bad connection: passes everything on, but cuts the first one after so many bytes.</summary>
    sealed class Cutter : IDisposable
    {
        readonly TcpListener _l = new(IPAddress.Loopback, 0);
        public int Connections;
        public string Address => _l.LocalEndpoint.ToString()!;

        public Cutter(IPEndPoint to, int after)
        {
            _l.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient a;
                    try { a = await _l.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    var b = new TcpClient();
                    await b.ConnectAsync(to);
                    var left = Interlocked.Increment(ref Connections) == 1 ? after : long.MaxValue;
                    _ = Pass(a, b, long.MaxValue);
                    _ = Pass(b, a, left);
                }
            });
        }

        static async Task Pass(TcpClient from, TcpClient to, long left)
        {
            try
            {
                var buffer = new byte[1 << 16];
                int n;
                while (left > 0 && (n = await from.GetStream().ReadAsync(buffer)) > 0)
                {
                    await to.GetStream().WriteAsync(buffer.AsMemory(0, n));
                    left -= n;
                }
            }
            catch (Exception) { }
            from.Dispose();
            to.Dispose();
        }

        public void Dispose() => _l.Stop();
    }
}

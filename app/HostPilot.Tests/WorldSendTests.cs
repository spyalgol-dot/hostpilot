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
        foreach (var name in new[] { "ana", "ben" })
            if (Directory.Exists(Path.Combine(Paths.Backups, "hand-over-" + name))) Directory.Delete(Path.Combine(Paths.Backups, "hand-over-" + name), true);
        Directory.Delete(_root, true);
    }

    ServerInstance Pc(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "hand-over-" + name)).FullName; // backups go by this name, and other tests make some too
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

    // ---------- taking turns ----------

    static readonly SharedWorld.JoinRequest Plain = new(null, null, "Ana", 0, 0, false, false);

    /// <summary>What getting a turn as a new server comes to, without downloading Minecraft.</summary>
    async Task<ServerInstance> BenHostsAsync()
    {
        await WorldSend.StartAsync(_ana, "Ana", _log, turns: true);
        var code = WorldSend.ReadCode(_ana.Sending!.Now.Code);
        var get = Get(code);
        await UntilAsync("asking");
        Assert.True(_ana.Sending!.Now.Turns);
        Assert.Null(_ana.Turn); // not before the friend has all of it
        _ana.Sending.Decide(true);
        var world = await get;
        await GoneAsync(_ana);
        var ben = Pc("ben");
        WorldSend.Place(ben, world, Path.Combine(_root, "in-Ben"));
        ben.SetTurn(new WorldTurn(code.W!, true, world.By, DateTime.UtcNow, code.R));
        return ben;
    }

    /// <summary>One turn, one friend: the code is used up and the window closes by itself.</summary>
    static async Task GoneAsync(ServerInstance s)
    {
        for (var i = 0; s.Sending != null; i++)
        {
            Assert.True(i < 400, "the code still works");
            await Task.Delay(25);
        }
    }

    async Task<WorldSend.CodeText> SendBackAsync(ServerInstance ben)
    {
        await WorldSend.StartAsync(ben, "Ben", _log, turns: true);
        _ = Task.Run(async () =>
        {
            while (ben.Sending is { } s)
            {
                if (s.Now.State == "asking") s.Decide(true);
                await Task.Delay(25);
            }
        });
        return WorldSend.ReadCode(ben.Sending!.Now.Code);
    }

    [Fact]
    public async Task AWorldGoesToAFriendAndComesBack()
    {
        var ben = await BenHostsAsync();
        Assert.False(_ana.Turn!.Mine);
        Assert.Equal("Ben", _ana.Turn.Friend);
        await _ana.StartAsync(); // never two at once
        Assert.Equal(ServerState.Stopped, _ana.State);
        Assert.Contains("It's Ben's turn", _ana.Error);
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorldSend.StartAsync(_ana, "Ana", _log, turns: true)); // nor can it be passed on from here
        Assert.False(new ServerInstance(_ana.Dir, new Hub()).Turn!.Mine); // a restart of HostPilot changes nothing

        Write(ben, "world/level.dat", "after Ben");
        Write(ben, "world/region/r.1.0.mca", "a castle");
        File.Delete(Path.Combine(ben.WorldDir, "DIM-1", "region", "r.0.0.mca"));
        var code = await SendBackAsync(ben);
        Assert.Equal(_ana.Turn.World, code.W);
        await WorldSend.BackAsync(_ana, code, Plain, _log);
        await GoneAsync(ben);

        Assert.Equal("after Ben", File.ReadAllText(Path.Combine(_ana.WorldDir, "level.dat")));
        Assert.Equal("a castle", File.ReadAllText(Path.Combine(_ana.WorldDir, "region", "r.1.0.mca")));
        Assert.False(File.Exists(Path.Combine(_ana.WorldDir, "DIM-1", "region", "r.0.0.mca")));
        Assert.Contains(_lines, l => l.StartsWith("Getting 2 files")); // the big ones were here already
        Assert.Single(await Backups.ListAsync(_ana)); // as it was before
        Assert.True(_ana.Turn is { Mine: true, Friend: "Ben", Round: 2 });
        Assert.Null(_ana.Error);
        Assert.False(ben.Turn!.Mine);
        Assert.False(Directory.Exists(WorldSend.Into(code)));
    }

    [Fact]
    public async Task ADropAtTheLastMomentNeverMakesTwoTurns()
    {
        await WorldSend.StartAsync(_ana, "Ana", _log, turns: true);
        var code = WorldSend.ReadCode(_ana.Sending!.Now.Code);
        using var cut = new Cutter(IPEndPoint.Parse(code.A[0]), int.MaxValue, now: () => _ana.Turn != null); // the "yours" gets lost
        var get = Get(code with { A = [cut.Address] });
        await UntilAsync("asking");
        _ana.Sending!.Decide(true);
        await get; // and is said again, without a second question
        Assert.Equal(2, cut.Connections);
        await GoneAsync(_ana);
        Assert.False(_ana.Turn!.Mine);
    }

    [Fact]
    public async Task WhatArrivedIsntAskedForAgainWhenPuttingItInPlaceFailed()
    {
        var ben = await BenHostsAsync();
        Write(ben, "world/level.dat", "after Ben");
        var code = await SendBackAsync(ben);
        await WorldSend.DownloadAsync(code, "Ana", WorldSend.Into(code), _log, TimeSpan.FromSeconds(20)); // then this PC lost its power
        await GoneAsync(ben);
        Assert.False(_ana.Turn!.Mine);
        await WorldSend.BackAsync(_ana, code, Plain, _log); // the friend's PC isn't needed any more
        Assert.Equal("after Ben", File.ReadAllText(Path.Combine(_ana.WorldDir, "level.dat")));
        Assert.True(_ana.Turn!.Mine);
    }

    [Fact]
    public async Task TakenBackWithoutTheFriendMeansAskingFirst()
    {
        Assert.Throws<InvalidOperationException>(() => WorldSend.TakeBack(_ana));
        var ben = await BenHostsAsync();
        Assert.Throws<InvalidOperationException>(() => WorldSend.StopTurns(_ana));
        WorldSend.TakeBack(_ana);
        Assert.True(_ana.Turn is { Mine: true, Taken: true });
        Write(_ana, "world/level.dat", "after Ana");
        Write(ben, "world/level.dat", "after Ben");
        var code = await SendBackAsync(ben);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => WorldSend.BackAsync(_ana, code, Plain, _log));
        Assert.Contains("two versions", e.Message);
        Assert.Equal("after Ana", File.ReadAllText(Path.Combine(_ana.WorldDir, "level.dat")));
        Assert.True(ben.Turn!.Mine); // nothing left Ben's PC

        await WorldSend.BackAsync(_ana, code, Plain with { Replace = true }, _log);
        Assert.Equal("after Ben", File.ReadAllText(Path.Combine(_ana.WorldDir, "level.dat")));
        Assert.Single(await Backups.ListAsync(_ana)); // what Ana built is in there
        Assert.True(_ana.Turn is { Mine: true, Taken: false });
        WorldSend.StopTurns(_ana);
        Assert.Null(new ServerInstance(_ana.Dir, new Hub()).Turn);
    }

    [Fact]
    public async Task AnotherVersionOrADamagedNoteChangesNothing()
    {
        var ben = await BenHostsAsync();
        var code = await SendBackAsync(ben);
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorldSend.BackAsync(_ana, code with { M = "1.21.5" }, Plain, _log));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorldSend.BackAsync(_ana, code with { C = true }, Plain, _log));
        Assert.True(ben.Turn!.Mine);
        var copy = await Assert.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(WorldSend.ReadCode(ben.Sending!.Now.Code.Replace("HPSEND2-", "HPSEND1-")))); // a turn is never taken for a copy
        Assert.Contains("complete code", copy.Message);
        File.WriteAllText(Path.Combine(_ana.Dir, ".hostpilot", "turn.json"), "{ half");
        Assert.Null(new ServerInstance(_ana.Dir, new Hub()).Turn);
    }

    /// <summary>A bad connection: passes everything on, but cuts the first one after so many bytes, or at a moment.</summary>
    sealed class Cutter : IDisposable
    {
        readonly TcpListener _l = new(IPAddress.Loopback, 0);
        public int Connections;
        public string Address => _l.LocalEndpoint.ToString()!;

        public Cutter(IPEndPoint to, int after, Func<bool>? now = null)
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
                    var first = Interlocked.Increment(ref Connections) == 1;
                    _ = Pass(a, b, long.MaxValue, null);
                    _ = Pass(b, a, first ? after : long.MaxValue, first ? now : null);
                }
            });
        }

        static async Task Pass(TcpClient from, TcpClient to, long left, Func<bool>? now)
        {
            try
            {
                var buffer = new byte[1 << 16];
                int n;
                while (left > 0 && (n = await from.GetStream().ReadAsync(buffer)) > 0)
                {
                    if (now?.Invoke() == true) break;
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

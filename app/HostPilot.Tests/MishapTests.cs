using System.Net.Sockets;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Things that go wrong halfway: a power cut, a file another program holds, Stop at a bad moment. Nothing may be lost.</summary>
[Collection("SafeChange.TryStart")]
public sealed class MishapTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-mishap-").FullName;
    readonly ServerInstance _s;
    readonly Func<ServerInstance, CancellationToken, Task<SafeChange.Outcome>> _tryStart = SafeChange.TryStart;

    sealed class Quiet : IProgress<string> { public void Report(string value) { } }

    public MishapTests()
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Put(dir, "server.properties", "level-name=world\nserver-port=25565\n");
        Put(dir, "world/level.dat", "first");
        Put(dir, "world/region/r.0.0.mca", "region");
        Put(dir, "mods/a.jar", "a");
        new ServerConfig { Name = "Test", McVersion = "1.21.4" }.Save(dir);
        _s = new ServerInstance(dir, new Hub());
    }

    public void Dispose()
    {
        SafeChange.TryStart = _tryStart;
        if (Directory.Exists(Backups.Dir(_s))) Directory.Delete(Backups.Dir(_s), true);
        Files.TryDeleteFolder(_root); // the shared world may still be putting its own things away
    }

    static void Put(string dir, string file, string text)
    {
        var path = Path.Combine(dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    void Put(string file, string text) => Put(_s.Dir, file, text);
    string Read(string file) => File.ReadAllText(Path.Combine(_s.Dir, file));
    bool Has(string file) => Path.Exists(Path.Combine(_s.Dir, file));

    // ---------- restoring ----------

    [Fact] // the world was already set aside and the restored one put in, the mods not yet
    public void ARestoreThePcWentOffInIsUndone()
    {
        Put(".hostpilot/restore/moving.json", """[{"Item":"world","Had":true},{"Item":"mods","Had":true},{"Item":"config","Had":false}]""");
        Directory.CreateDirectory(Path.Combine(_s.Dir, ".hostpilot", "restore", "old"));
        Directory.Move(Path.Combine(_s.Dir, "world"), Path.Combine(_s.Dir, ".hostpilot", "restore", "old", "world"));
        Put("world/level.dat", "from the backup");
        Put("config/x.toml", "from the backup");
        Put(".hostpilot/restore/new/mods/b.jar", "from the backup");

        var again = new ServerInstance(_s.Dir, new Hub()); // HostPilot opens again
        Assert.Null(again.Error);
        Assert.Equal("first", Read("world/level.dat"));
        Assert.Equal("region", Read("world/region/r.0.0.mca"));
        Assert.True(Has("mods/a.jar") && !Has("mods/b.jar") && !Has("config") && !Has(".hostpilot/restore"));
    }

    [Fact] // between the two moves of one item: it's nowhere to be seen in the server
    public void NothingIsMissingAfterAPowerCutBetweenTwoMoves()
    {
        Put(".hostpilot/restore/moving.json", """[{"Item":"world","Had":true}]""");
        Directory.CreateDirectory(Path.Combine(_s.Dir, ".hostpilot", "restore", "old"));
        Directory.Move(Path.Combine(_s.Dir, "world"), Path.Combine(_s.Dir, ".hostpilot", "restore", "old", "world"));
        Put(".hostpilot/restore/new/world/level.dat", "from the backup");
        Backups.Recover(_s);
        Assert.Equal("first", Read("world/level.dat"));
    }

    [Fact]
    public async Task ARestoreThatCantMoveAFolderPutsEverythingBack()
    {
        if (!OperatingSystem.IsWindows()) return; // only Windows refuses to move a folder with an open file in it
        var backup = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Put("world/level.dat", "second");
        Put("server.properties", "level-name=world\nserver-port=25999\n");
        using (new FileStream(Path.Combine(_s.Dir, "mods", "a.jar"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Backups.RestoreAsync(_s, backup, new Quiet()));
            Assert.Contains("back to how it was", e.Message);
        }
        Assert.Equal("second", Read("world/level.dat"));
        Assert.Contains("25999", Read("server.properties"));
        Assert.Equal("a", Read("mods/a.jar"));
        await Backups.RestoreAsync(_s, backup, new Quiet()); // and it works once the file is free
        Assert.Equal("first", Read("world/level.dat"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileInUseIsNotedAndStaysAfterARestore(bool small)
    {
        if (!OperatingSystem.IsWindows()) return; // Linux doesn't keep other programs from reading
        _s.UpdateConfig(c => c.SmallBackups = small);
        Put("world/data/map.db", "the live map's own");
        string backup;
        using (var held = new FileStream(Path.Combine(_s.Dir, "world", "data", "map.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            held.Lock(0, 1000); // as databases do
            backup = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
            held.Unlock(0, 1000);
        }
        Put("world/level.dat", "second");
        await Backups.RestoreAsync(_s, backup, new Quiet());
        Assert.Equal("first", Read("world/level.dat"));
        Assert.Equal("the live map's own", Read("world/data/map.db"));
    }

    // ---------- shared worlds ----------

    string Fetched(params string[] contents)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "fetched")).FullName;
        foreach (var c in contents)
        {
            File.WriteAllText(Path.Combine(dir, "x"), c);
            File.Move(Path.Combine(dir, "x"), Path.Combine(dir, StorageFiles.Hash(Path.Combine(dir, "x"))), true);
        }
        return dir;
    }

    WorldFiles.Entry Entry(string content)
    {
        var file = Path.Combine(_root, "hash");
        File.WriteAllText(file, content);
        return new(StorageFiles.Hash(file), content.Length);
    }

    [Fact]
    public void AWorldThatDoesntFitLeavesTheOldOneWhole()
    {
        Directory.CreateDirectory(Path.Combine(_s.Dir, "world", "z.dat")); // a folder where a file should go
        Put("world/z.dat/inside", "mine");
        var fetched = Fetched("second", "z");
        var want = new Dictionary<string, WorldFiles.Entry> { ["world/level.dat"] = Entry("second"), ["world/a.dat"] = Entry("second"), ["world/z.dat"] = Entry("z") };
        var have = WorldFiles.Read(WorldFiles.Scan(_s), null);
        have.Remove("world/z.dat/inside");
        Action swap = () => WorldFiles.Swap(_s, want, have, fetched);
        Assert.NotNull(Record.Exception(swap));
        Assert.Equal("first", Read("world/level.dat"));
        Assert.Equal("region", Read("world/region/r.0.0.mca"));
        Assert.Equal("mine", Read("world/z.dat/inside"));
        Assert.False(Has("world/a.dat"));
    }

    [Fact] // the PC went off after level.dat was set aside: what's still in its place mustn't be deleted
    public void AnUnfinishedSwapLosesNothing()
    {
        Put(".hostpilot/world-swap/journal.json", """{"Added":["world/new.dat"]}""");
        Put(".hostpilot/world-swap/old/world/level.dat", "first");
        Put("world/level.dat", "half of the new o");
        Put("world/new.dat", "new");
        WorldFiles.Recover(_s);
        Assert.Equal("first", Read("world/level.dat"));
        Assert.Equal("region", Read("world/region/r.0.0.mca"));
        Assert.False(Has("world/new.dat") || Has(".hostpilot/world-swap"));
    }

    [Fact] // everything was in place, only the clearing up wasn't done
    public void AFinishedSwapIsntUndone()
    {
        Put(".hostpilot/world-swap/done.json", """{"Added":["world/new.dat"]}""");
        Put(".hostpilot/world-swap/old/world/level.dat", "older");
        Put("world/new.dat", "new");
        WorldFiles.Recover(_s);
        Assert.Equal("first", Read("world/level.dat"));
        Assert.Equal("new", Read("world/new.dat"));
        Assert.False(Has(".hostpilot/world-swap"));
    }

    [Fact]
    public async Task ANoteCanBeReadWhileItsReplaced()
    {
        var store = new FolderStorage(Directory.CreateDirectory(Path.Combine(_root, "cloud")).FullName, false);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var writer = Task.Run(async () =>
        {
            for (var i = 0; !stop.IsCancellationRequested; i++)
                if (i % 7 == 6) await store.DeleteAsync("lock.json");
                else await store.WriteAsync("lock.json", new byte[2000]);
        });
        while (!stop.IsCancellationRequested)
            Assert.True(await store.ReadAsync("lock.json", 5000) is null or { Length: 2000 }); // whole or not there, never an error
        await writer;
    }

    // ---------- a new world ----------

    [Fact]
    public void AnImportThatFailsLeavesTheWorld()
    {
        Assert.Throws<IOException>(() => WorldImport.Replace(_s, to =>
        {
            Put(to, "level.dat", "half");
            throw new IOException("The drive is full.");
        }));
        Assert.Equal("first", Read("world/level.dat"));
        Assert.False(Has(".hostpilot/new-world"));
        WorldImport.Replace(_s, to => Put(to, "level.dat", "new"));
        Assert.Equal("new", Read("world/level.dat"));
        Assert.False(Has("world/region") || Has(".hostpilot/new-world"));
    }

    // ---------- several things at once ----------

    [Fact]
    public async Task OneChangeAtATime()
    {
        var (started, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        SafeChange.TryStart = async (_, _) => { started.SetResult(); await go.Task; return SafeChange.Outcome.Works; };
        var first = SafeChange.RunAsync(_s, "changing", "before-change", () => { }, null, new Quiet());
        await started.Task;
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => SafeChange.RunAsync(_s, "changing", "before-change", () => throw new Exception("never"), null, new Quiet()));
        Assert.Contains("still changing", e.Message);
        Assert.True(_s.Changing); // the second one leaves the first one's mark alone
        go.SetResult();
        await first;
        Assert.False(_s.Changing);
    }

    [Fact]
    public async Task ChangesThatCantBeBackedUpDontHappen()
    {
        SafeChange.TryStart = (_, _) => throw new Exception("never");
        var changed = false;
        using (_s.Exclusive("importing a world"))
            await Assert.ThrowsAsync<InvalidOperationException>(() => SafeChange.RunAsync(_s, "changing", "before-change", () => changed = true, null, new Quiet()));
        Assert.False(changed || _s.Changing);
    }

    [Fact]
    public void AJobsLinesAreWholeWithManyWriters()
    {
        var job = new ServerManager.Job();
        Parallel.For(0, 8, t =>
        {
            for (var i = 0; i < 500; i++)
                if (i % 5 == 0) _ = job.Lines.Count(l => l.Length > 0);
                else job.Add($"{t} {i}");
        });
        Assert.Equal(8 * 400, job.Lines.Count);
    }

    // ---------- the schedule ----------

    [Theory]
    [InlineData("00:00", "2026-12-24 23:59:40", "2026-12-25 00:00:40", true)] // midnight belongs to the next day
    [InlineData("04:00", "2026-12-25 03:59:10", "2026-12-25 04:02:30", true)] // a round that came late
    [InlineData("04:00", "2026-12-25 04:00:10", "2026-12-25 04:00:59", false)] // done already
    [InlineData("04:00", "2026-12-25 03:00:00", "2026-12-25 07:00:00", false)] // the PC was asleep
    public async Task RunsWhatWasDueSinceTheLastLook(string time, string last, string now, bool runs)
    {
        _s.UpdateConfig(c => c.Schedule = [new ScheduledTask { Time = time, Action = "command", Command = "list" }]);
        _s.State = ServerState.Running;
        _s.ScheduleSeen = Date(last);
        await Upkeep.MinuteAsync(_s, Date(now));
        await Upkeep.MinuteAsync(_s, Date(now).AddSeconds(30)); // and only once
        _s.State = ServerState.Stopped;
        Assert.Equal(runs ? 1 : 0, _s.Log().Count(l => l.Contains("Scheduled command")));

        static DateTime Date(string s) => DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---------- starting and stopping ----------

    [Theory]
    [InlineData("[12:00:00] [Server thread/INFO]: Stopping the server", true)]
    [InlineData("[12:00:00] [Server thread/INFO]: [Steve: Stopping the server]", true)]
    [InlineData("[12:00:00] [Server thread/INFO]: <Steve> Stopping the server", false)] // a player only says so
    [InlineData("[12:00:00] [Server thread/INFO]: [Not Secure] <Steve> [x: Stopping the server]", false)]
    [InlineData("[12:00:00] [Server thread/INFO]: Steve joined", false)]
    public void KnowsWhoStopsTheServer(string line, bool stops) => Assert.Equal(stops, ServerInstance.SaysStopping(line));

    [Fact]
    public async Task StopWhileItsStillGettingReadyWins()
    {
        var before = SharedWorld.SettleSynced;
        var cloud = Directory.CreateDirectory(Path.Combine(_root, "cloud")).FullName;
        try
        {
            SharedWorld.SettleSynced = TimeSpan.Zero;
            await SharedWorld.ShareAsync(_s, cloud, null, "Ana", new Quiet());
            SharedWorld.SettleSynced = TimeSpan.FromSeconds(1); // the look whether someone else starts it too
            var start = _s.StartAsync();
            for (var i = 0; i < 100 && _s.State != ServerState.Starting; i++) await Task.Delay(10);
            Assert.Equal(ServerState.Starting, _s.State);
            await _s.StopAsync();
            Assert.Equal(ServerState.Stopped, _s.State);
            await start.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(ServerState.Stopped, _s.State);
            Assert.False(_s.IsRunning);
            Assert.Null(_s.Error);
            Assert.Contains(_s.Log(), l => l.Contains("Stopped before it had started"));
        }
        finally { SharedWorld.SettleSynced = before; }
    }

    [Fact]
    public async Task ADeletedServerDoesntStartAgain()
    {
        using var gone = _s.Retire();
        await _s.StartAsync();
        Assert.Equal(ServerState.Stopped, _s.State);
        Assert.Throws<InvalidOperationException>(() => _s.Exclusive("importing a world"));
    }

    // On the pool, not on xUnit's own few threads: busy tests next door can hold those longer than this waits.
    [Fact]
    public Task ASleepingServerSurvivesSomeoneWhoHangsUp() => Task.Run(async () =>
    {
        var port = Net.FreePort(41000);
        var woken = new TaskCompletionSource();
        using var sleeper = new SleepListener(port, "asleep", () => { woken.TrySetResult(); return Task.CompletedTask; });
        sleeper.Start();
        for (var i = 0; i < 20; i++)
        {
            using var c = new TcpClient("127.0.0.1", port);
            c.LingerState = new LingerOption(true, 0); // hangs up at once
        }
        using var friend = new TcpClient("127.0.0.1", port);
        var s = friend.GetStream();
        await SleepListener.WritePacket(s, 0, [.. SleepListener.VarInt(777), .. SleepListener.String("me"), 0x64, 0xa2, .. SleepListener.VarInt(2)], default);
        await SleepListener.WritePacket(s, 0, SleepListener.String("Steve"), default);
        await woken.Task.WaitAsync(TimeSpan.FromSeconds(10));
    });

    [Fact]
    public void NumbersAreWrittenTheSameEverywhere()
    {
        var was = System.Globalization.CultureInfo.CurrentCulture;
        var all = System.Globalization.CultureInfo.DefaultThreadCurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            PlainNumbers.Use();
            Assert.Equal("1.5", $"{1.5}");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = was;
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = all;
        }
    }

    // ---------- names, files and settings ----------

    [Fact]
    public void NewServersGetAFolderOfTheirOwn()
    {
        var made = new System.Collections.Concurrent.ConcurrentBag<string>();
        try
        {
            Parallel.For(0, 12, _ => made.Add(Paths.NewServerDir("Mishap twelve at once")));
            Assert.Equal(12, made.Distinct().Count());
            var con = Paths.NewServerDir("CON");
            made.Add(con);
            Assert.StartsWith("server-con", Path.GetFileName(con)); // Windows keeps "con" for itself
            var name = Paths.NewServerDir("Mishap " + new string('x', 200));
            made.Add(name);
            Assert.True(Path.GetFileName(name).Length <= 44);
        }
        finally { foreach (var d in made) Directory.Delete(d); }
    }

    [Fact] // a setting written twice: Minecraft goes by the last one
    public void ASettingWrittenTwiceIsChangedForReal()
    {
        Put("server.properties", "max-players=5\nmotd=hi\nmax-players=9\n");
        var props = PropertiesFile.Load(Path.Combine(_s.Dir, "server.properties"));
        props.Set("max-players", "20");
        props.Save(Path.Combine(_s.Dir, "server.properties"));
        Assert.Equal("20", PropertiesFile.Load(Path.Combine(_s.Dir, "server.properties")).Get("max-players"));
        Assert.Equal(1, Read("server.properties").Split("max-players").Length - 1);
    }

    [Theory]
    [InlineData(new byte[] { 0x63, 0x61, 0x66, 0xE9 }, "caf\u00e9")] // an old Windows program's file
    [InlineData(new byte[] { 0x63, 0x61, 0x66, 0xC3, 0xA9 }, "caf\u00e9")]
    public void OldTextFilesAreReadRight(byte[] bytes, string text) => Assert.Equal(text, FilesApi.Words(bytes));

    [Fact]
    public async Task AModpackThatIsntOneLeavesNoServerBehind()
    {
        var file = Path.Combine(_root, "pack.mrpack");
        File.WriteAllText(file, "not a zip");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Mods.InstallPackAsync(file, "Mishap broken pack", 4096, 25565, false, new Quiet()));
        Assert.False(Directory.Exists(Path.Combine(Paths.Servers, "mishap-broken-pack")));
    }

    [Fact]
    public void ASnapshotThatCantBeWrittenStopsNothing()
    {
        Put(".hostpilot/snapshots", "a file where the folder should be");
        var things = new System.Text.Json.Nodes.JsonObject { ["0"] = new System.Text.Json.Nodes.JsonObject { ["id"] = "minecraft:stone" } };
        Assert.Null(Record.Exception(() => _s.Snapshots.Take(Guid.NewGuid().ToString(), "Steve", "leave", things, [], null)));
    }

    [Fact]
    public async Task ASmallProgramThatHangsIsClosed()
    {
        var psi = OperatingSystem.IsWindows() ? new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") : new System.Diagnostics.ProcessStartInfo("sleep", "61.7");
        (psi.RedirectStandardOutput, psi.RedirectStandardError, psi.UseShellExecute, psi.CreateNoWindow) = (true, true, false, true);
        var from = Environment.TickCount64;
        Assert.Null(await HostPilot.Core.Tailscale.OutputAsync(psi, TimeSpan.FromMilliseconds(400)));
        Assert.True(Environment.TickCount64 - from < 20_000);
    }

    // ---------- the internet ----------

    /// <summary>Gives its first bytes, then nothing more, like a line that went dead without saying so.</summary>
    sealed class DeadLine : MemoryStream
    {
        bool _given;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_given) await Task.Delay(Timeout.Infinite, ct);
            _given = true;
            buffer.Span[0] = 1;
            return 1;
        }
    }

    [Fact]
    public async Task ADownloadThatGoesQuietEnds()
    {
        var got = 0;
        var e = await Assert.ThrowsAsync<IOException>(() => Http.ReadAllAsync(new DeadLine(), 16, x => { got += x.Length; return ValueTask.CompletedTask; }, default, TimeSpan.FromMilliseconds(200)));
        Assert.Contains("stopped halfway", e.Message);
        Assert.Equal(1, got);
        // Cancelled by the person: that isn't the line's fault, and says so.
        using var stop = new CancellationTokenSource(100);
        Exception? mine = null;
        try { await Http.ReadAllAsync(new DeadLine(), 16, _ => ValueTask.CompletedTask, stop.Token); } catch (Exception x) { mine = x; }
        Assert.True(mine is OperationCanceledException);
    }

    [Theory]
    [InlineData("too much", 3)]
    [InlineData("damaged", 7)]
    [InlineData("cut", 9)]
    public async Task AWrongFileLeavesNothingBehind(string text, long size)
    {
        var file = Path.Combine(_root, "piece");
        await Assert.ThrowsAsync<IOException>(() => StorageFiles.SaveCheckedAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), file, new string('0', 64), size, default));
        Assert.False(File.Exists(file));
        Assert.False(File.Exists(file + ".part"));
    }

    // ---------- settings ----------

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", false)]
    [InlineData("TRUE", false)]
    [InlineData("false", true)]
    [InlineData("False", true)]
    [InlineData("no", true)] // Minecraft takes anything but true as false
    [InlineData("", true)]
    public void KnowsWhenAccountsArentChecked(string? mode, bool unchecked_) => Assert.Equal(unchecked_, ServerInstance.Unchecked(mode));

    [Fact] // switched off by hand in the file while the server has a public address
    public async Task AServerAnyoneCanJoinAsAnyoneDoesntStart()
    {
        Put("server.properties", "level-name=world\nserver-port=25565\nonline-mode=no\n");
        _s.UpdateConfig(c => c.Connection = Connections.Playit);
        await _s.StartAsync();
        Assert.Contains("without a Minecraft account", _s.Error ?? "");
        Assert.False(_s.IsRunning);
    }

    [Theory]
    [InlineData('[', ']')]
    [InlineData('{', '}')]
    public void SettingsNobodyWritesDontBringTheAppDown(char open, char close)
    {
        var inside = open == '{' ? "{\"a\":" : "[";
        var text = "{\"a\":" + string.Concat(Enumerable.Repeat(inside, 100_000)) + "1" + new string(close, 100_000) + "}";
        Assert.Empty(ModSettings.Read(text, ".json"));
    }
}

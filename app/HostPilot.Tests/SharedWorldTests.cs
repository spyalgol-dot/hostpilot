using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>One world and two pretend PCs that take turns hosting it, with everything that can go wrong in between.</summary>
[Collection("SafeChange.TryStart")] // the classes that stand in for Java take turns
public sealed class SharedWorldTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-shared-").FullName;
    readonly List<string> _lines = [];
    readonly IProgress<string> _log;
    readonly string _cloud;

    sealed class Lines(List<string> to) : IProgress<string> { public void Report(string value) { lock (to) to.Add(value); } }

    public SharedWorldTests()
    {
        _log = new Lines(_lines);
        _cloud = Directory.CreateDirectory(Path.Combine(_root, "cloud")).FullName;
        SharedWorld.SettleSynced = SharedWorld.SettleDirect = TimeSpan.Zero;
    }

    public void Dispose()
    {
        foreach (var d in Directory.GetDirectories(_root, "pc-*"))
            if (Directory.Exists(Path.Combine(Paths.Backups, Path.GetFileName(d)))) Directory.Delete(Path.Combine(Paths.Backups, Path.GetFileName(d)), true);
        Directory.Delete(_root, true);
    }

    static void Write(ServerInstance s, string file, string text)
    {
        var path = Path.Combine(s.Dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    static string Read(ServerInstance s, string file) => File.ReadAllText(Path.Combine(s.Dir, file));
    static bool Has(ServerInstance s, string file) => File.Exists(Path.Combine(s.Dir, file));

    ServerInstance Pc(string name, bool world = false, string mc = "1.21.4")
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, $"pc-{name}-{Guid.NewGuid():n}")).FullName;
        new ServerConfig { Name = "Our World", McVersion = mc }.Save(dir);
        var s = new ServerInstance(dir, new Hub());
        Write(s, "server.properties", "level-name=world\nserver-port=25565\ndifficulty=hard\nonline-mode=true\n");
        if (!world) return s;
        Write(s, "world/level.dat", "day 1");
        Write(s, "world/region/r.0.0.mca", new string('a', 50_000));
        Write(s, "world/region/r.0.1.mca", new string('b', 50_000));
        return s;
    }

    /// <summary>A second PC in the group, as joining leaves it but without downloading Minecraft.</summary>
    ServerInstance Friend(string name, ServerInstance of, string mc = "1.21.4")
    {
        var s = Pc(name, mc: mc);
        var note = Json.Read<SharedWorld.Note>(Path.Combine(of.Dir, ".hostpilot", "shared.json"))!;
        Json.Write(Path.Combine(s.Dir, ".hostpilot", "shared.json"), new SharedWorld.Note
            { Name = note.Name, Folder = note.Folder, Synced = true, MyName = name, MemberId = Convert.ToHexString(Guid.NewGuid().ToByteArray()[..8]).ToLowerInvariant() });
        if (note.Folder == null) SharedKeys.Save(s.Id, SharedKeys.Load(of.Id));
        s.Shared = SharedWorld.Load(s);
        return s;
    }

    async Task<(ServerInstance ana, ServerInstance ben)> GroupAsync()
    {
        var ana = Pc("Ana", world: true);
        await SharedWorld.ShareAsync(ana, _cloud, null, "Ana", _log);
        return (ana, Friend("Ben", ana));
    }

    static async Task PlayAsync(ServerInstance s, string file, string text)
    {
        await s.Shared!.BeforeStartAsync();
        Write(s, file, text);
        await s.Shared.AfterStopAsync();
    }

    string Store => Directory.GetDirectories(Path.Combine(_cloud, "HostPilot shared worlds")).Single();
    string[] Stored(string dir) => Directory.Exists(Path.Combine(Store, dir)) ? Directory.GetFiles(Path.Combine(Store, dir), "*", SearchOption.AllDirectories) : [];

    [Fact]
    public async Task TheWorldGoesBackAndForth()
    {
        var (ana, ben) = await GroupAsync();
        Write(ben, "server.properties", "level-name=world\nserver-port=25570\ndifficulty=easy\nonline-mode=true\nview-distance=6\n");
        await PlayAsync(ben, "world/region/r.0.0.mca", "ben built a house");
        Assert.Equal("day 1", Read(ben, "world/level.dat"));
        Assert.Equal("hard", ben.Props().Get("difficulty")); // part of how the world plays
        Assert.Equal("25570", ben.Props().Get("server-port")); // this PC's own business
        Assert.Equal(4, Stored("files").Length); // only the changed file was sent
        File.Delete(Path.Combine(ben.Dir, "world", "region", "r.0.1.mca"));
        await PlayAsync(ben, "world/level.dat", "day 2");

        await ana.Shared!.BeforeStartAsync();
        Assert.Equal("ben built a house", Read(ana, "world/region/r.0.0.mca"));
        Assert.Equal("day 2", Read(ana, "world/level.dat"));
        Assert.False(Has(ana, "world/region/r.0.1.mca")); // gone there, so gone here
        Assert.False(Directory.Exists(Path.Combine(ana.Dir, ".hostpilot", "shared-files")));
        Assert.True(ana.Shared.Hosting);
    }

    /// <summary>Updating mods starts the server to try them: what a crash does to the world there is nobody else's business.</summary>
    [Fact]
    public async Task AChangeThatCrashesNeverReachesTheGroup()
    {
        var (ana, ben) = await GroupAsync();
        await PlayAsync(ben, "world/region/r.0.0.mca", "ben built a house");
        var tryStart = SafeChange.TryStart;
        try
        {
            var stored = Stored("versions").Length;
            SafeChange.TryStart = (s, _) =>
            {
                Assert.True(s.Changing && s.Shared!.Hosting);
                Assert.Equal("ben built a house", Read(s, "world/region/r.0.0.mca"));
                Write(s, "world/region/r.0.0.mca", "broken");
                return Task.FromResult(SafeChange.Outcome.Crashed);
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => SafeChange.RunAsync(ana, "updating the mods", "before-update", () => { }, null, _log));
            for (var i = 0; i < 100 && ana.Shared!.Hosting; i++) await Task.Delay(50); // it lets go in the background
            Assert.False(ana.Shared!.Hosting);
            Assert.Equal(stored, Stored("versions").Length);
            Assert.Equal("ben built a house", Read(ana, "world/region/r.0.0.mca"));
        }
        finally { SafeChange.TryStart = tryStart; }
    }

    [Fact]
    public async Task OnlyOnePcHostsAtATime()
    {
        var (ana, ben) = await GroupAsync();
        await ana.Shared!.BeforeStartAsync();
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => ben.Shared!.BeforeStartAsync());
        Assert.Contains("Ana is hosting this world right now", e.Message);
        Assert.False(ben.Shared!.Hosting);
        await ana.Shared.AfterStopAsync();
        await ben.Shared.BeforeStartAsync();
        Assert.True(ben.Shared.Hosting);
    }

    [Fact] // Both press Start in the same second: at most one gets it
    public async Task TwoStartsAtOnce()
    {
        var (ana, ben) = await GroupAsync();
        SharedWorld.SettleSynced = TimeSpan.FromMilliseconds(300);
        async Task<bool> Start(ServerInstance s)
        {
            try { await s.Shared!.BeforeStartAsync(); return true; }
            catch (InvalidOperationException) { return false; }
        }
        var got = await Task.WhenAll(Task.Run(() => Start(ana)), Task.Run(() => Start(ben)));
        Assert.Equal(1, got.Count(x => x));
    }

    [Fact] // Ben's PC lost power while hosting: the others have to say it's fine, and his play isn't thrown away
    public async Task AHostThatVanished()
    {
        var (ana, ben) = await GroupAsync();
        await ben.Shared!.BeforeStartAsync();
        Write(ben, "world/level.dat", "ben's unsent day");
        foreach (var f in Stored("hosting")) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-2));

        var e = await Assert.ThrowsAsync<AskHostException>(() => ana.Shared!.BeforeStartAsync());
        Assert.Equal("stale", e.Allow);
        Assert.Equal("stale", ana.Shared!.Ask);
        ana.Shared.Allow("stale");
        await PlayAsync(ana, "world/level.dat", "ana went on");

        // Ben's PC is back on: it finds out, keeps his copy, and asks.
        var again = SharedWorld.Load(ben)!;
        ben.Shared = again;
        await again.AfterStopAsync();
        Assert.True(again.Conflict);
        Assert.False(again.Hosting);
        Assert.Equal("ben's unsent day", Read(ben, "world/level.dat"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => again.BeforeStartAsync());

        // He picks the group's: his own day stays in his backups.
        var newest = SharedWorld.Newest(await SharedWorld.VersionsAsync(new FolderStorage(Store, false), null)).Single().Version.Id;
        await again.UseAsync(newest, _log);
        Assert.Equal("ana went on", Read(ben, "world/level.dat"));
        Assert.False(again.Conflict);
        Assert.Single(await Backups.ListAsync(ben));
        await again.BeforeStartAsync();
    }

    [Fact]
    public async Task PickingYourOwnCopyMakesItTheNewestForEveryone()
    {
        var (ana, ben) = await GroupAsync();
        await PlayAsync(ben, "world/level.dat", "ben's");
        Write(ana, "world/level.dat", "ana's");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => ana.Shared!.BeforeStartAsync());
        Assert.Contains("Pick which one", e.Message);
        Assert.Equal("ana's", Read(ana, "world/level.dat")); // never replaced without asking
        await ana.Shared!.UseAsync("mine", _log);
        await ben.Shared!.BeforeStartAsync();
        Assert.Equal("ana's", Read(ben, "world/level.dat"));
    }

    [Fact]
    public async Task AnOlderVersionCanBeBroughtBack()
    {
        var (ana, ben) = await GroupAsync();
        var first = SharedWorld.Newest(await SharedWorld.VersionsAsync(new FolderStorage(Store, false), null)).Single().Version.Id;
        await PlayAsync(ben, "world/level.dat", "griefed");
        await ana.Shared!.UseAsync(first, _log);
        Assert.Equal("day 1", Read(ana, "world/level.dat"));
        await ben.Shared!.BeforeStartAsync();
        Assert.Equal("day 1", Read(ben, "world/level.dat"));
    }

    [Fact] // The sync app hasn't brought every file yet
    public async Task HalfAnUploadNeverTouchesTheWorldHere()
    {
        var (ana, ben) = await GroupAsync();
        await PlayAsync(ben, "world/level.dat", "day 2");
        await PlayAsync(ben, "world/region/r.0.0.mca", "house");
        var late = Stored("files").OrderBy(File.GetLastWriteTimeUtc).Last();
        File.Move(late, late + ".later");
        await Assert.ThrowsAsync<InvalidOperationException>(() => ana.Shared!.BeforeStartAsync());
        Assert.Equal("day 1", Read(ana, "world/level.dat"));
        Assert.False(ana.Shared!.Hosting);

        File.WriteAllText(late, "hous"); // cut short
        await Assert.ThrowsAsync<InvalidOperationException>(() => ana.Shared!.BeforeStartAsync());
        Assert.Equal("day 1", Read(ana, "world/level.dat"));

        File.Move(late + ".later", late, true);
        await ana.Shared.BeforeStartAsync();
        Assert.Equal("house", Read(ana, "world/region/r.0.0.mca"));
    }

    [Fact] // Ben has stopped, but the version he saved is still on its way
    public async Task KnowsWhenNewerPlayIsStillComing()
    {
        var (ana, ben) = await GroupAsync();
        await PlayAsync(ben, "world/level.dat", "day 2");
        var newest = Stored("versions").Order().Last();
        File.Move(newest, Path.Combine(_root, "later"));
        var e = await Assert.ThrowsAsync<AskHostException>(() => ana.Shared!.BeforeStartAsync());
        Assert.Equal("late", e.Allow);
        File.Move(Path.Combine(_root, "later"), newest);
        await ana.Shared!.BeforeStartAsync();
        Assert.Equal("day 2", Read(ana, "world/level.dat"));
    }

    [Fact]
    public async Task WhenTheStorageIsGoneTheHostDecides()
    {
        var (ana, ben) = await GroupAsync();
        var (at, away) = (Store, Path.Combine(_root, "unplugged"));
        Directory.Move(at, away);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ana.Shared!.BeforeStartAsync());
        Assert.Equal("offline", ana.Shared!.Ask);
        ana.Shared.Allow("offline");
        await ana.Shared.BeforeStartAsync();
        Write(ana, "world/level.dat", "played offline");
        await ana.Shared.AfterStopAsync();
        Assert.True(ana.Shared.Hosting); // not sent yet
        Assert.Contains("keeps trying", ana.Shared.Problem);
        Directory.Move(away, at);
        await ana.Shared.AfterStopAsync();
        Assert.Null(ana.Shared.Problem);
        await ben.Shared!.BeforeStartAsync();
        Assert.Equal("played offline", Read(ben, "world/level.dat"));
    }

    [Fact]
    public async Task ServersThatDontFitAreRefused()
    {
        var (ana, _) = await GroupAsync();
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Friend("Cy", ana, "1.20.1").Shared!.BeforeStartAsync());
        Assert.Contains("this server is", e.Message);
        var dee = Friend("Dee", ana);
        Write(dee, "server.properties", "level-name=world\nonline-mode=false\n");
        Assert.Contains("lose their items", (await Assert.ThrowsAsync<InvalidOperationException>(() => dee.Shared!.BeforeStartAsync())).Message);
        Assert.False(dee.Shared!.Hosting);
    }

    [Fact]
    public async Task KeepsTenVersionsAndNoFalseNewest()
    {
        var (ana, ben) = await GroupAsync();
        for (var i = 0; i < 14; i++) await PlayAsync(i % 2 == 0 ? ben : ana, "world/level.dat", $"day {i + 2}");
        Assert.Equal(10, Stored("versions").Length);
        var all = await SharedWorld.VersionsAsync(new FolderStorage(Store, false), null);
        Assert.Single(SharedWorld.Newest(all));
        // Any one of them missing (cleaned up, not synced yet) doesn't make an older one the newest.
        foreach (var gone in all.Skip(1)) Assert.Single(SharedWorld.Newest(all.Where(k => k != gone).ToList()));
        Assert.Equal(17, Stored("files").Length); // files nobody needs wait a few days before they go
    }

    [Fact] // Someone in the group sends a list that tries to write outside the world
    public async Task RefusesFilesThatDontBelong()
    {
        var (ana, ben) = await GroupAsync();
        await PlayAsync(ben, "world/level.dat", "day 2");
        var newest = Stored("versions").Order().Last();
        var good = File.ReadAllText(newest);
        foreach (var bad in new[] { "world/../../evil.txt", "world/run.bat", "/etc/x", "world/a:b", "mods/evil.jar", "world/CON", "world/x./y", "World/level.dat" })
        {
            File.WriteAllText(newest, good.Replace("world/region/r.0.0.mca", bad));
            await Assert.ThrowsAsync<InvalidOperationException>(() => ana.Shared!.BeforeStartAsync());
            Assert.Equal("day 1", Read(ana, "world/level.dat"));
        }
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
    }

    [Fact]
    public async Task OnlyHarmlessSettingsTravel()
    {
        var s = SharedWorld.GameSettings(new Dictionary<string, string>
            { ["difficulty"] = "normal", ["gamemode"] = "creative\nonline-mode=false", ["online-mode"] = "false", ["rcon.password"] = "x", ["pvp"] = "true" });
        Assert.Equal("difficulty,pvp", string.Join(',', s.Keys.Order()));
        Assert.Equal("Ben", SharedWorld.Clean("\u202eBen\n§c", 3));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task LeavingKeepsBothCopies()
    {
        var (ana, ben) = await GroupAsync();
        await PlayAsync(ben, "world/level.dat", "day 2");
        await ben.Shared!.LeaveAsync();
        Assert.Null(ben.Shared);
        Assert.Null(SharedWorld.Load(ben));
        Assert.Equal("day 2", Read(ben, "world/level.dat"));
        await ana.Shared!.BeforeStartAsync();
        Assert.Equal("day 2", Read(ana, "world/level.dat"));
    }

    [Fact]
    public async Task FindsASharedWorldInAFolder()
    {
        await GroupAsync();
        foreach (var at in new[] { _cloud, Path.Combine(_cloud, "HostPilot shared worlds"), Store })
        {
            var found = Assert.Single(await SharedWorld.LookAsync(at, null));
            Assert.Equal("Our World", found.Name);
            Assert.Equal("1.21.4", found.Mc);
            Assert.Equal("Ana", found.By);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => SharedWorld.LookAsync(Directory.CreateDirectory(Path.Combine(_root, "none")).FullName, null));
    }

    // ---------- swapping a world ----------

    [Fact] // The PC lost power halfway through putting the new world in place
    public void AnUnfinishedSwapIsUndone()
    {
        var s = Pc("Ana", world: true);
        var work = Path.Combine(s.Dir, ".hostpilot", "world-swap");
        Directory.CreateDirectory(Path.Combine(work, "old", "world"));
        File.Move(Path.Combine(s.Dir, "world", "level.dat"), Path.Combine(work, "old", "world", "level.dat"));
        Write(s, "world/region/new.mca", "half");
        File.WriteAllText(Path.Combine(work, "journal.json"), JsonSerializer.Serialize(new { added = new[] { "world/region/new.mca", "world/level.dat", "world/../server.properties" } }));
        _ = new ServerInstance(s.Dir, new Hub());
        Assert.Equal("day 1", Read(s, "world/level.dat"));
        Assert.False(Has(s, "world/region/new.mca"));
        Assert.True(Has(s, "server.properties"));
        Assert.False(Directory.Exists(work));
    }

    [Fact] // Paper keeps the Nether beside the world, others inside it: the group's copy is the same either way
    public void PapersNetherTravelsInsideTheWorld()
    {
        var s = Pc("Ana", world: true);
        Write(s, "world_nether/DIM-1/region/r.0.0.mca", "nether");
        Assert.True(WorldFiles.Scan(s).ContainsKey("world/DIM-1/region/r.0.0.mca"));
        Assert.False(WorldFiles.Scan(s).Keys.Any(k => k.Contains("world_nether")));
    }

    // ---------- buckets ----------

    [Fact] // The example in Amazon's own description of Signature Version 4 ("GET Object")
    public void SignsLikeAmazonsExample()
    {
        const string empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = "examplebucket.s3.amazonaws.com", ["range"] = "bytes=0-9", ["x-amz-content-sha256"] = empty, ["x-amz-date"] = "20130524T000000Z",
        };
        var auth = BucketStorage.Sign("GET", "/test.txt", "", headers, empty, "AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", "us-east-1",
            new DateTime(2013, 5, 24, 0, 0, 0, DateTimeKind.Utc));
        Assert.Contains("Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", auth);
    }

    [Theory]
    [InlineData("1234.r2.cloudflarestorage.com", "auto")]
    [InlineData("s3.us-west-004.backblazeb2.com", "us-west-004")]
    [InlineData("s3.eu-central-1.amazonaws.com", "eu-central-1")]
    public void KnowsTheRegion(string host, string region) => Assert.Equal(region, BucketStorage.Region(host));

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("https://user:pass@example.com")]
    [InlineData("https://example.com/other")]
    [InlineData("")]
    public void RefusesOddEndpoints(string endpoint) => Assert.Throws<InvalidOperationException>(() => BucketStorage.CleanEndpoint(endpoint, "worlds"));

    [Fact]
    public async Task ABucketWorksTheSameWay()
    {
        using var bucket = new PretendBucket();
        BucketStorage.AllowThisPc = true;
        var keys = new BucketStorage.Keys(bucket.Url, "worlds", "id", "secret", "");
        var ana = Pc("Ana", world: true);
        await SharedWorld.ShareAsync(ana, null, keys, "Ana", _log);
        Assert.False(Read(ana, ".hostpilot/shared.json").Contains("secret")); // the key isn't in the server folder
        var code = ana.Shared!.InviteCode(null, null);
        var found = Assert.Single(await SharedWorld.LookAsync(null, " " + code + "\n"));
        Assert.Equal("Our World", found.Name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SharedWorld.LookAsync(null, code[..40]));

        var ben = Friend("Ben", ana);
        bucket.FailNext = 2; // a hiccup is tried again
        await PlayAsync(ben, "world/level.dat", "day 2");
        await ana.Shared.BeforeStartAsync();
        Assert.Equal("day 2", Read(ana, "world/level.dat"));

        bucket.Refuse = true; // the owner took the key away
        var e = await Assert.ThrowsAsync<IOException>(() => new BucketStorage(SharedKeys.Load(ben.Id)).ListAsync("versions/"));
        Assert.Contains("isn't allowed", e.Message);
        await ana.Shared.AfterStopAsync();
        SharedKeys.Forget(ana.Id);
        SharedKeys.Forget(ben.Id);
    }

    [Fact]
    public void AServerCanBeDeletedOnAPcThatNeverSharedAWorld()
    {
        var keys = Path.Combine(Paths.Root, "shared"); // the tests' own home: only this class puts keys there
        if (Directory.Exists(keys)) Directory.Delete(keys, true);
        var id = "gone-" + Guid.NewGuid().ToString("n")[..6];
        var dir = Directory.CreateDirectory(Path.Combine(Paths.Servers, id)).FullName;
        new ServerConfig { Name = id }.Save(dir);
        var mgr = new ServerManager(new Hub());
        Assert.Equal(id, mgr.Get(id).Config.Name);
        mgr.Delete(id);
        Assert.False(Directory.Exists(dir));
        Assert.DoesNotContain(id, mgr.All.Select(s => s.Id));
    }

    [Fact] // a file that isn't there is an empty answer; a bucket that isn't there must never look like one
    public async Task ABucketThatWasDeletedIsntAnEmptyWorld()
    {
        using var bucket = new PretendBucket();
        BucketStorage.AllowThisPc = true;
        var storage = new BucketStorage(new BucketStorage.Keys(bucket.Url, "worlds", "id", "secret", "our-world"));
        Assert.Null(await storage.ReadAsync("latest.json", 1000));
        bucket.Gone = true;
        foreach (var act in new Func<Task>[] { () => storage.ReadAsync("latest.json", 1000), () => storage.WriteAsync("latest.json", [1, 2, 3]), () => storage.ListAsync("versions/") })
            Assert.Contains("no bucket with that name", (await Assert.ThrowsAsync<IOException>(act)).Message);
    }

    /// <summary>Just enough of S3: put, get, delete and list (two at a time), refusing content that doesn't match its hash.</summary>
    sealed class PretendBucket : IDisposable
    {
        readonly HttpListener _http = new();
        readonly SortedDictionary<string, (byte[] data, DateTime at)> _files = new(StringComparer.Ordinal);
        public string Url { get; }
        public int FailNext;
        public bool Refuse, Gone;

        public PretendBucket()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
            probe.Stop();
            _http.Prefixes.Add(Url + "/");
            _http.Start();
            _ = Task.Run(async () =>
            {
                try { while (true) { var c = await _http.GetContextAsync(); _ = Task.Run(() => Answer(c)); } }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
            });
        }

        void Answer(HttpListenerContext c)
        {
            using var body = new MemoryStream();
            c.Request.InputStream.CopyTo(body);
            var (status, answer) = (200, Array.Empty<byte>());
            var key = Uri.UnescapeDataString(c.Request.Url!.AbsolutePath)["/worlds".Length..].TrimStart('/');
            lock (_files)
            {
                if (Refuse) (status, answer) = (403, Encoding.UTF8.GetBytes("<Error><Code>AccessDenied</Code></Error>"));
                else if (Gone) (status, answer) = (404, Encoding.UTF8.GetBytes("<Error><Code>NoSuchBucket</Code></Error>"));
                else if (FailNext > 0) (FailNext, status) = (FailNext - 1, 503);
                else if (c.Request.HttpMethod == "PUT")
                {
                    if (StorageFiles.Hash(body.ToArray()) != c.Request.Headers["x-amz-content-sha256"]) status = 400;
                    else _files[key] = (body.ToArray(), DateTime.UtcNow);
                }
                else if (c.Request.HttpMethod == "DELETE") _files.Remove(key);
                else if (key.Length == 0)
                {
                    var after = c.Request.QueryString["continuation-token"] ?? "";
                    var all = _files.Where(f => f.Key.StartsWith(c.Request.QueryString["prefix"]!) && string.CompareOrdinal(f.Key, after) > 0).ToList();
                    answer = Encoding.UTF8.GetBytes("<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">" + $"<IsTruncated>{(all.Count > 2 ? "true" : "false")}</IsTruncated>"
                        + (all.Count > 2 ? $"<NextContinuationToken>{all[1].Key}</NextContinuationToken>" : "")
                        + string.Concat(all.Take(2).Select(f => $"<Contents><Key>{f.Key}</Key><Size>{f.Value.data.Length}</Size><LastModified>{f.Value.at:yyyy-MM-ddTHH:mm:ss.fffZ}</LastModified></Contents>")) + "</ListBucketResult>");
                }
                else if (_files.TryGetValue(key, out var file)) answer = file.data;
                else status = 404;
            }
            c.Response.StatusCode = status;
            c.Response.OutputStream.Write(answer);
            c.Response.Close();
        }

        public void Dispose() => _http.Close();
    }
}

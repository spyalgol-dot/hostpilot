using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Backups that only add what changed, with a password, tested, as a server, and one area of the map.</summary>
[Collection("BackupTools.Install")] // one stand-in for downloading Minecraft
public sealed class SmallBackupTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-small-").FullName;
    readonly ServerInstance _s;
    static readonly IProgress<string> Quiet = new Progress<string>();

    public SmallBackupTests()
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(dir);
        new ServerConfig { Name = "Small", McVersion = "1.21.4", Loader = "vanilla", BackupKeep = 50 }.Save(dir);
        _s = new ServerInstance(dir, new Hub());
        Write("server.properties", "level-name=world\nserver-port=25565\nmotd=Small\n");
        Write("server.jar", "program");
        Level();
    }

    public void Dispose()
    {
        if (Directory.Exists(Backups.Dir(_s))) Directory.Delete(Backups.Dir(_s), true);
        var key = Path.Combine(Paths.Root, "backup-keys", $"{_s.Id}.key");
        if (File.Exists(key)) File.Delete(key);
        Directory.Delete(_root, true);
    }

    string At(string rel) => Path.Combine(_s.Dir, rel.Replace('/', Path.DirectorySeparatorChar));

    void Write(string rel, string text) => Write(rel, Encoding.UTF8.GetBytes(text));
    void Write(string rel, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(rel))!);
        File.WriteAllBytes(At(rel), data);
    }

    /// <summary>The smallest level.dat that says which Minecraft saved it.</summary>
    void Level()
    {
        using var nbt = new MemoryStream();
        void Text(string t) { var b = Encoding.UTF8.GetBytes(t); nbt.Write([(byte)(b.Length >> 8), (byte)b.Length]); nbt.Write(b); }
        void Tag(byte type, string name) { nbt.WriteByte(type); Text(name); }
        Tag(10, ""); Tag(10, "Data"); Tag(10, "Version"); Tag(8, "Name"); Text("1.21.4");
        nbt.Write([0, 0, 0]);
        using var packed = new MemoryStream();
        using (var z = new GZipStream(packed, CompressionMode.Compress, true)) z.Write(nbt.ToArray());
        Write("world/level.dat", packed.ToArray());
    }

    static byte[] Noise(int size, int seed) { var b = new byte[size]; new Random(seed).NextBytes(b); return b; }

    static byte[] Chunk(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var c = new byte[5 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(c, data.Length + 1);
        c[4] = 3;
        data.CopyTo(c, 5);
        return c;
    }

    static byte[] Map(params (int x, int z, string text)[] chunks)
    {
        var r = new Region();
        foreach (var (x, z, text) in chunks) r.Chunks[(x & 31) + (z & 31) * 32] = Chunk(text);
        return r.Save();
    }

    string? ChunkAt(string rel, int x, int z) =>
        Region.Load(At(rel)).Chunks[(x & 31) + (z & 31) * 32] is { } c ? Encoding.UTF8.GetString(c.AsSpan(5)) : null;

    static long Size(string dir) => new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    [Fact]
    public async Task TheSecondBackupOnlyAddsWhatChanged()
    {
        var map = Noise(5 << 20, 1);
        Write("world/region/r.0.0.mca", map);
        var first = await Backups.CreateAsync(_s, "manual");
        var one = Backups.Room(_s);
        Assert.True(one > 5 << 20);
        map[3 << 20] ^= 1;
        Write("world/region/r.0.0.mca", map);
        Write("world/new.txt", "hi");
        await Backups.CreateAsync(_s, "manual");
        Assert.True(Backups.Room(_s) - one < 3 << 19, $"{Backups.Room(_s) - one}");

        Write("world/region/r.0.0.mca", "gone");
        await Backups.RestoreAsync(_s, Path.GetFileName(first), Quiet);
        map[3 << 20] ^= 1;
        Assert.Equal(map, File.ReadAllBytes(At("world/region/r.0.0.mca")));
        Assert.False(File.Exists(At("world/new.txt")));
        Assert.Equal(3, (await Backups.ListAsync(_s)).Count); // and one from before the restore
        Assert.True(File.Exists(At("server.jar")));
    }

    [Fact]
    public async Task OldBackupsGoWithoutHurtingNewerOnes()
    {
        _s.UpdateConfig(c => c.BackupKeep = 2);
        for (var i = 0; i < 5; i++)
        {
            Write("world/same.dat", Noise(2 << 20, 99));
            Write("world/other.dat", Noise(4 << 20, i));
            await Backups.CreateAsync(_s, "manual");
        }
        var list = await Backups.ListAsync(_s);
        Assert.Equal(2, list.Count);
        Assert.True(Backups.Room(_s) < 13 << 20, $"{Backups.Room(_s) >> 20} MB"); // what two need, plus at most the half of a pack
        foreach (var b in list) Assert.Null(await BackupTools.TestAsync(_s, b.File));
        await Backups.RestoreAsync(_s, list[1].File, Quiet);
        Assert.Equal(Noise(4 << 20, 3), File.ReadAllBytes(At("world/other.dat")));
        Assert.Equal(Noise(2 << 20, 99), File.ReadAllBytes(At("world/same.dat")));
    }

    [Fact]
    public async Task DamageIsFoundAndTheNextBackupIsWholeAgain()
    {
        Write("world/region/r.0.0.mca", Map((0, 0, "house")));
        Write("world/big.dat", Noise(1 << 20, 5));
        var file = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Assert.Null(await BackupTools.TestAsync(_s, file));
        Assert.NotNull((await Backups.ListAsync(_s))[0].Tested);

        var pack = Directory.GetFiles(Path.Combine(Backups.Dir(_s), "packs"))[0];
        var all = File.ReadAllBytes(pack);
        all[all.Length / 2] ^= 0xFF;
        File.WriteAllBytes(pack, all);
        Assert.Contains("damaged", await BackupTools.TestAsync(_s, file));
        Assert.Contains("damaged", (await Backups.ListAsync(_s))[0].Problem);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Backups.RestoreAsync(_s, file, Quiet));
        Assert.True(File.Exists(At("world/big.dat")));

        // A new backup must not lean on the broken piece.
        var next = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Assert.Null(await BackupTools.TestAsync(_s, next));
    }

    [Fact]
    public async Task ACutOffMapIsReported()
    {
        var map = Map((0, 0, "house"), (1, 0, "garden"));
        Write("world/region/r.0.0.mca", map[..^5000]);
        var file = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Assert.Contains("1 part of the world map", await BackupTools.TestAsync(_s, file));
        _s.UpdateConfig(c => c.SmallBackups = false);
        file = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Assert.True(file.EndsWith(".zip"));
        Assert.Contains("1 part of the world map", await BackupTools.TestAsync(_s, file));
        Write("world/region/r.0.0.mca", map);
        Assert.Null(await BackupTools.TestAsync(_s, Path.GetFileName(await Backups.CreateAsync(_s, "manual"))));
    }

    [Fact]
    public async Task LockedBackupsShowNothingWithoutThePassword()
    {
        Assert.Throws<InvalidOperationException>(() => Backups.SetLock(_s, "short"));
        Write("world/secret.txt", new string('x', 5000) + "the hidden base is at 1000 64 1000");
        Backups.SetLock(_s, "correct horse");
        var path = await Backups.CreateAsync(_s, "manual");
        foreach (var f in Directory.GetFiles(Backups.Dir(_s), "*", SearchOption.AllDirectories))
        {
            var text = Encoding.Latin1.GetString(File.ReadAllBytes(f));
            Assert.DoesNotContain("secret.txt", text);
            Assert.DoesNotContain("hidden base", text);
        }
        Assert.True((await Backups.ListAsync(_s))[0].Locked);

        // On another PC: only the folder and the password.
        Assert.Throws<InvalidOperationException>(() => BackupTools.Open(Backups.Dir(_s), Path.GetFileName(path), "wrong horse"));
        Backups.SetLock(_s, "a new password"); // the older backup opens with the new one too
        var (_, key) = BackupTools.Open(Backups.Dir(_s), Path.GetFileName(path), "a new password");
        Backups.Unpack(path, key, Path.Combine(_root, "out"), null, default);
        Assert.Contains("hidden base", File.ReadAllText(Path.Combine(_root, "out", "world", "secret.txt")));

        // Switched off: the next one is open, and both kinds restore here.
        Backups.SetLock(_s, null);
        await Backups.CreateAsync(_s, "manual");
        Assert.False((await Backups.ListAsync(_s))[0].Locked);
        Write("world/secret.txt", "changed");
        await Backups.RestoreAsync(_s, Path.GetFileName(path), Quiet);
        Assert.Contains("hidden base", File.ReadAllText(At("world/secret.txt")));
    }

    [Fact]
    public async Task ASecondCopyStandsOnItsOwn()
    {
        var usb = Directory.CreateDirectory(Path.Combine(_root, "usb")).FullName;
        Backups.SetCopyTo(_s, usb);
        Backups.SetLock(_s, "correct horse");
        Write("world/a.dat", Noise(1 << 20, 7));
        await Backups.CreateAsync(_s, "manual");
        Write("world/b.dat", Noise(1 << 20, 8));
        await Backups.CreateAsync(_s, "manual");
        Assert.Null(_s.BackupCopyProblem);

        var found = await BackupTools.FindAsync(usb);
        Assert.Equal(1, found.Count);
        Assert.Equal((_s.Id, 2, true), (found[0].Server, found[0].Count, found[0].Locked));
        Directory.Delete(Backups.Dir(_s), true); // the disk died
        var (path, key) = BackupTools.Open(found[0].Dir, found[0].File, "correct horse");
        var zips = await BackupTools.ToZipAsync(path, key, "test-" + _s.Id, Quiet);
        var zip = Directory.GetFiles(zips, $"test-{_s.Id}-*.zip")[0];
        using (var z = ZipFile.OpenRead(zip))
            Assert.Equal(1 << 20, (int)z.GetEntry("world/b.dat")!.Length);
        File.Delete(zip);
    }

    [Fact]
    public async Task ABackupBecomesAServerOfItsOwn()
    {
        Write("world/region/r.0.0.mca", Map((0, 0, "house")));
        Write("mods/a.jar", "mod");
        _s.UpdateConfig(c => c.BackupLocked = true); // the password belongs to the old server's folder
        Backups.SetLock(_s, "correct horse");
        var path = await Backups.CreateAsync(_s, "manual");
        var was = BackupTools.Install;
        var mgr = new ServerManager(new Hub());
        var name = $"Again {Guid.NewGuid():n}"[..20];
        string? id = null;
        try
        {
            BackupTools.Install = (c, dir, _, _) =>
            {
                File.WriteAllText(Path.Combine(dir, "server.jar"), c.McVersion);
                File.WriteAllText(Path.Combine(dir, "server.properties"), "wrong");
                return Task.FromResult(new ServerTypes.Installed(null, ["-jar", "server.jar"]));
            };
            id = await BackupTools.ToServerAsync(mgr, path, Backups.KeyFor(_s, path), name, Quiet);
            var made = mgr.Get(id);
            Assert.Equal(name, made.Config.Name);
            Assert.False(made.Config.BackupLocked);
            Assert.Equal("backup", ServerCopy.Kind(made.Id, made.Config));
            Assert.Equal("1.21.4", File.ReadAllText(Path.Combine(made.Dir, "server.jar")));
            Assert.Equal("mod", File.ReadAllText(Path.Combine(made.Dir, "mods", "a.jar")));
            Assert.Contains("motd=" + name, File.ReadAllText(Path.Combine(made.Dir, "server.properties")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => BackupTools.ToServerAsync(mgr, path, null, name, Quiet));
        }
        finally
        {
            BackupTools.Install = was;
            if (id != null) Directory.Delete(mgr.Get(id).Dir, true);
        }
    }

    [Fact]
    public async Task OneAreaComesBackAndTheRestStays()
    {
        Write("world/region/r.0.0.mca", Map((0, 0, "house"), (5, 5, "far")));
        Write("world/region/r.-1.0.mca", Map((-1, 0, "garden")));
        Write("world/entities/r.0.0.mca", Map((0, 0, "cow")));
        var file = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));

        Write("world/region/r.0.0.mca", Map((0, 0, "crater"), (1, 0, "new path"), (5, 5, "far, but built on")));
        Write("world/region/r.-1.0.mca", Map((-1, 0, "burnt")));
        Write("world/entities/r.0.0.mca", Map((0, 0, "creeper"), (5, 5, "horse")));
        Write("world/poi/r.0.0.mca", Map((0, 0, "bed")));
        await AreaRestore.RunAsync(_s, file, "overworld", 4, 8, 10, Quiet);

        Assert.Equal("house", ChunkAt("world/region/r.0.0.mca", 0, 0));
        Assert.Equal("garden", ChunkAt("world/region/r.-1.0.mca", -1, 0));
        Assert.Equal("cow", ChunkAt("world/entities/r.0.0.mca", 0, 0));
        Assert.Equal("far, but built on", ChunkAt("world/region/r.0.0.mca", 5, 5));
        Assert.Equal("horse", ChunkAt("world/entities/r.0.0.mca", 5, 5));
        Assert.Equal("new path", ChunkAt("world/region/r.0.0.mca", 1, 0)); // not there back then: left alone
        Assert.Contains("before-area", (await Backups.ListAsync(_s))[0].File);
    }

    [Fact]
    public async Task AnAreaNobodyHadVisitedChangesNothing()
    {
        Write("world/region/r.0.0.mca", Map((0, 0, "house")));
        var file = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Write("world/region/r.0.0.mca", Map((0, 0, "house"), (9, 9, "tower")));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => AreaRestore.RunAsync(_s, file, "overworld", 9 * 16, 9 * 16, 5, Quiet));
        Assert.Contains("nothing there", e.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AreaRestore.RunAsync(_s, file, "nether", 0, 0, 5, Quiet));
        Assert.Equal("tower", ChunkAt("world/region/r.0.0.mca", 9, 9));
    }

    [Fact]
    public async Task TheNetherIsFoundInEitherLayout()
    {
        Write("world/DIM-1/region/r.0.0.mca", Map((0, 0, "fortress")));
        var file = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Directory.Delete(At("world/DIM-1"), true);
        Write("world_nether/DIM-1/region/r.0.0.mca", Map((0, 0, "lava")));
        await AreaRestore.RunAsync(_s, file, "nether", 0, 0, 5, Quiet);
        Assert.Equal("fortress", ChunkAt("world_nether/DIM-1/region/r.0.0.mca", 0, 0));
    }
}

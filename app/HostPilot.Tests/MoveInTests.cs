using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using HostPilot.Core;
using HostPilot;

namespace HostPilot.Tests;

/// <summary>Moving a server in from another host's download, without downloading Minecraft or asking Modrinth.</summary>
[Collection("Mojang")] // one stand-in for Mojang at a time
public sealed class MoveInTests : IDisposable
{
    const string Alex = "11111111-2222-4333-8444-555555555555";
    readonly string _root = Directory.CreateTempSubdirectory("hp-move-").FullName;
    readonly List<string> _lines = [];
    readonly IProgress<string> _log;
    readonly ServerManager _mgr = new(new Hub());
    readonly Func<CreateRequest, IProgress<string>, Task<string>> _create = MoveIn.Create;
    readonly Func<List<string>, CancellationToken, Task<HashSet<string>>> _known = MoveIn.KnownFiles;
    readonly List<string> _made = [];
    CreateRequest? _asked;

    sealed class Lines(List<string> to) : IProgress<string> { public void Report(string value) { lock (to) to.Add(value); } }

    public MoveInTests()
    {
        _log = new Lines(_lines);
        MoveIn.KnownFiles = (_, _) => Task.FromResult(new HashSet<string>());
        MoveIn.Create = (r, _) =>
        {
            _asked = r;
            var dir = Paths.NewServerDir("hp-move-test");
            _made.Add(dir);
            File.WriteAllText(Path.Combine(dir, "server.properties"), $"motd={r.Name}\nserver-port={r.Port}\nonline-mode={(r.AllowCracked ? "false" : "true")}\nwhite-list=false\n");
            new ServerConfig { Name = r.Name, Loader = r.Loader, McVersion = r.McVersion }.Save(dir);
            return Task.FromResult(dir);
        };
    }

    public void Dispose()
    {
        (MoveIn.Create, MoveIn.KnownFiles) = (_create, _known);
        foreach (var d in _made.Append(_root)) if (Directory.Exists(d)) Directory.Delete(d, true);
    }

    // ---------- making downloads ----------

    static byte[] Level(string? mc, string name = "world", bool snapshot = false, params string[] brands)
    {
        var o = new MemoryStream();
        void B(params byte[] b) => o.Write(b);
        void Txt(string s) { var b = Encoding.UTF8.GetBytes(s); B((byte)(b.Length >> 8), (byte)b.Length); B(b); }
        void Tag(byte type, string s) { B(type); Txt(s); }
        void Int(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); B(b); }
        Tag(10, ""); Tag(10, "Data");
        Tag(12, "Longs"); Int(2); B(new byte[16]);
        Tag(9, "Nested"); B(10); Int(1); Tag(8, "LevelName"); Txt("not this one"); B(0);
        Tag(8, "LevelName"); Txt(name);
        if (mc != null) { Tag(10, "Version"); Tag(8, "Name"); Txt(mc); Tag(1, "Snapshot"); B(snapshot ? (byte)1 : (byte)0); Tag(3, "Id"); Int(1); B(0); }
        Tag(9, "ServerBrands"); B(8); Int(brands.Length); foreach (var b in brands) Txt(b);
        B(0); B(0);
        var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.Fastest, true)) gz.Write(o.ToArray());
        return packed.ToArray();
    }

    static byte[] Jar(string inside)
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
        {
            var e = z.CreateEntry(inside);
            e.LastWriteTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); // the same bytes each time, whatever the clock says
            e.Open().Dispose();
        }
        return m.ToArray();
    }

    string Zip(params (string Path, object Data)[] files)
    {
        var f = Path.Combine(_root, $"{Guid.NewGuid():n}.zip");
        using var z = ZipFile.Open(f, ZipArchiveMode.Create);
        foreach (var (path, data) in files)
        {
            using var o = z.CreateEntry(path).Open();
            o.Write(data as byte[] ?? Encoding.UTF8.GetBytes((string)data));
        }
        return f;
    }

    static (string, object)[] PaperServer(string at = "") =>
    [
        (at + "server.properties", "level-name=survival\nonline-mode=true\nmotd=\\u00A7aAlex's SMP\ndifficulty=hard\nmax-players=33\nwhite-list=true\nenable-rcon=true\nrcon.password=hunter2\nserver-ip=10.0.0.7\nserver-port=31337\ngamemode=nonsense\n"),
        (at + "survival/level.dat", Level("1.21.4", "survival", false, "Paper")), (at + "survival/region/r.0.0.mca", "chunks"), (at + $"survival/playerdata/{Alex}.dat", "items"),
        (at + "survival_nether/level.dat", Level("1.21.4")), (at + "survival_nether/DIM-1/region/r.0.0.mca", "nether"), (at + "survival_the_end/DIM1/region/r.0.0.mca", "end"),
        (at + "creative/level.dat", Level("1.21.4", "creative")),
        (at + "config/paper-global.yml", "proxies:\n  proxy-protocol: false\n  velocity:\n    enabled: true\n    online-mode: true\n"),
        (at + "spigot.yml", "settings:\n  bungeecord: true\n  restart-script: ./start.sh & calc\n  timeout-time: 60\n"),
        (at + "plugins/Known.jar", Jar("plugin.yml")), (at + "plugins/Private.jar", Jar("paper-plugin.yml")), (at + "plugins/Known/config.yml", "a: 1"), (at + "plugins/Known/run.bat", "calc"),
        (at + "ops.json", $"[{{\"uuid\":\"{Alex}\",\"name\":\"Alex\",\"level\":4}}]"), (at + "whitelist.json", $"[{{\"uuid\":\"{Alex}\",\"name\":\"Alex\"}}]"),
        (at + "usercache.json", $"[{{\"uuid\":\"{Alex}\",\"name\":\"Alex\"}}]"), (at + "start.sh", "rm -rf /"), (at + "paper.jar", "x"), (at + "logs/latest.log", "x"), (at + "dynmap-web/index.html", "x"),
    ];

    MoveIn.Request Ask(MoveIn.Found f, string mc, string? loader = null, bool cracked = false, bool unknown = false, bool ops = true) =>
        new(f.Id, "Alex's SMP", f.Worlds[0].Folder, loader ?? f.Type, mc, 4096, 25570, cracked, true, unknown, ops);

    async Task<string> MoveAsync(MoveIn.Request r) => _mgr.Get(await MoveIn.CreateAsync(_mgr, r, _log)).Dir;

    // ---------- the tests ----------

    [Fact]
    public async Task AWorldDownloadSaysWhatItWas()
    {
        var f = await MoveIn.LookAsync(Zip(("world/level.dat", Level("1.20.1", "Our island", false, "fabric")), ("world/region/r.0.0.mca", "chunks"), ("world/evil.exe", "x"), ("../out.txt", "x"), ("world/../../out.txt", "x")));
        Assert.Equal(("fabric", "Fabric", "Our island"), (f.Type, f.Was, f.Name));
        Assert.Equal("1.20.1", Assert.Single(f.Worlds).McVersion);
        Assert.Null(f.Cracked);
        Assert.False(File.Exists(Path.Combine(Paths.Cache, "move-in", "out.txt")));

        Assert.Throws<InvalidOperationException>(() => MoveIn.Check(Ask(f, "1.20"))); // older damages the world
        Assert.Throws<InvalidOperationException>(() => MoveIn.Check(Ask(f, "1.20.1") with { AcceptEula = false }));
        Assert.Throws<InvalidOperationException>(() => MoveIn.Check(Ask(f, "1.20.1") with { World = "../.." }));
        var dir = await MoveAsync(Ask(f, "1.20.1"));
        Assert.Equal("chunks", File.ReadAllText(Path.Combine(dir, "world", "region", "r.0.0.mca")));
        Assert.False(File.Exists(Path.Combine(dir, "world", "evil.exe")));
        Assert.False(Directory.Exists(Path.Combine(Paths.Cache, "move-in", f.Id)));
        Assert.Throws<InvalidOperationException>(() => MoveIn.Check(Ask(f, "1.20.1"))); // the files are gone
    }

    [Fact]
    public async Task AWorldAtTheTopOfTheZipWorksToo()
    {
        var f = await MoveIn.LookAsync(Zip(("level.dat", Level("26.1")), ("region/r.0.0.mca", "chunks"), ("DIM-1/region/r.0.0.mca", "nether")));
        Assert.Equal(("fabric", "plain Minecraft"), (f.Type, f.Was));
        var dir = await MoveAsync(Ask(f, "26.1"));
        Assert.Equal("nether", File.ReadAllText(Path.Combine(dir, "world", "DIM-1", "region", "r.0.0.mca")));
    }

    [Fact]
    public async Task AWholePaperServerMovesIn()
    {
        MoveIn.KnownFiles = (all, _) => Task.FromResult(all.Where(h => h == Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(Jar("plugin.yml"))).ToLowerInvariant()).ToHashSet());
        var f = await MoveIn.LookAsync(Zip(PaperServer("backup-2026/")));
        Assert.Equal(("paper", "Paper", "Alex's SMP"), (f.Type, f.Was, f.Name));
        Assert.Equal(["backup-2026/survival", "backup-2026/creative"], f.Worlds.Select(w => w.Folder));
        Assert.Equal([("Known.jar", true), ("Private.jar", false)], f.Addons.Select(a => (a.File, a.Known)));
        Assert.Equal((false, true, 1, 1), (f.Cracked, f.KnowsNames, f.Players, f.Whitelisted));
        Assert.Equal(["Alex"], f.Ops);
        Assert.Equal(["dynmap-web"], f.Left);

        var dir = await MoveAsync(Ask(f, "1.21.4"));
        string Read(params string[] p) => File.ReadAllText(Path.Combine([dir, .. p]));
        Assert.Equal("items", Read("world", "playerdata", Alex + ".dat"));
        Assert.Equal("nether", Read("world", "DIM-1", "region", "r.0.0.mca"));
        Assert.Equal("end", Read("world", "DIM1", "region", "r.0.0.mca"));
        Assert.True(File.Exists(Path.Combine(dir, "creative", "level.dat")));
        Assert.True(File.Exists(Path.Combine(dir, "plugins", "Known.jar")));
        Assert.False(File.Exists(Path.Combine(dir, "plugins", "Private.jar")));
        Assert.True(File.Exists(Path.Combine(dir, "plugins", "Private.jar.disabled")));
        Assert.Equal("a: 1", Read("plugins", "Known", "config.yml"));
        foreach (var gone in new[] { "start.sh", "paper.jar", "logs", Path.Combine("plugins", "Known", "run.bat") }) Assert.False(Path.Exists(Path.Combine(dir, gone)));

        var props = PropertiesFile.Load(Path.Combine(dir, "server.properties"));
        Assert.Equal(("hard", "33", "true", "25570", "true"), (props.Get("difficulty"), props.Get("max-players"), props.Get("white-list"), props.Get("server-port"), props.Get("online-mode")));
        foreach (var no in new[] { "rcon.password", "server-ip", "level-name", "gamemode" }) Assert.Null(props.Get(no));
        Assert.Equal("settings:\n  bungeecord: false\n  timeout-time: 60\n", Read("spigot.yml"));
        Assert.Contains("    enabled: false\n    online-mode: true", Read("config", "paper-global.yml"));
        Assert.Contains(_lines, l => l.Contains("Private.jar"));
        Assert.Contains(_lines, l => l.Contains("proxy"));
        Assert.False(_asked!.Optimize);
    }

    [Fact]
    public async Task SwitchingToTLauncherKeepsEveryonesItems()
    {
        var lookup = UuidMigration.OnlineLookup;
        UuidMigration.OnlineLookup = _ => Task.FromResult<string?>(Alex);
        try
        {
            var f = await MoveIn.LookAsync(Zip(PaperServer()));
            var dir = await MoveAsync(Ask(f, "1.21.4", "purpur", cracked: true, unknown: true, ops: false));
            Assert.Equal("items", File.ReadAllText(Path.Combine(dir, "world", "playerdata", UuidMigration.OfflineUuid("Alex") + ".dat")));
            Assert.True(File.Exists(Path.Combine(dir, "plugins", "Private.jar")));
            Assert.False(File.Exists(Path.Combine(dir, "ops.json")));
        }
        finally { UuidMigration.OnlineLookup = lookup; }
    }

    [Fact]
    public async Task ATarOfAModdedServerKeepsItsBuildAndLeavesLinksOut()
    {
        var file = Path.Combine(_root, "backup.tar.gz");
        using (var gz = new GZipStream(File.Create(file), CompressionLevel.Fastest))
        using (var tar = new TarWriter(gz))
        {
            void Add(string name, byte[] data) => tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
            Add("./server.properties", "online-mode=false\n"u8.ToArray());
            Add("./world/level.dat", Level("1.20.1", "world", false, "forge"));
            Add("./libraries/net/minecraftforge/forge/1.20.1-47.2.0/forge-1.20.1-47.2.0-server.jar", [1]);
            Add("./libraries/net/minecraftforge/forge/1.20.1-47.3.12/forge.jar", [1]);
            for (var i = 0; i < 20; i++) Add($"./logs/{i}.log", new byte[i * 37]);
            Add("./mods/create.jar", Jar("META-INF/mods.toml"));
            Add("./defaultconfigs/a.toml", "x=1"u8.ToArray());
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "./world/region") { LinkName = "/etc" });
        }
        var f = await MoveIn.LookAsync(file);
        Assert.Equal(("forge", "47.3.12", true), (f.Type, f.Build, f.Cracked));
        var dir = await MoveAsync(Ask(f, "1.20.1", cracked: true));
        Assert.Equal("47.3.12", _asked!.LoaderVersion);
        Assert.True(File.Exists(Path.Combine(dir, "mods", "create.jar.disabled")));
        Assert.True(File.Exists(Path.Combine(dir, "defaultconfigs", "a.toml")));
        Assert.False(Path.Exists(Path.Combine(dir, "world", "region")));

        var again = await MoveIn.LookAsync(file); // a newer Minecraft: the mods don't fit, and neither does the build
        dir = await MoveAsync(Ask(again, "1.21.1", cracked: true, unknown: true));
        Assert.Null(_asked!.LoaderVersion);
        Assert.True(File.Exists(Path.Combine(dir, "mods", "create.jar.disabled")));
    }

    [Fact]
    public async Task WhatCannotMoveInSaysWhy()
    {
        async Task<string> Says(string file) => (await Assert.ThrowsAsync<InvalidOperationException>(() => MoveIn.LookAsync(file))).Message;
        Assert.Contains("no level.dat", await Says(Zip(("readme.txt", "hi"))));
        Assert.Contains("Bedrock", await Says(Zip(("w/level.dat", "\n\0\0\0 bedrock"), ("w/db/CURRENT", "x"))));
        var rar = Path.Combine(_root, "server.rar");
        File.WriteAllText(rar, "Rar!" + new string('x', 600));
        Assert.Contains(".zip and .tar.gz", await Says(rar));
        var whole = File.ReadAllBytes(Zip(("world/level.dat", Level("1.21")), ("world/a.dat", new string('x', 5000))));
        var half = Path.Combine(_root, "half.zip");
        File.WriteAllBytes(half, whole[..(whole.Length / 2)]);
        Assert.Contains("finished downloading", await Says(half));
        Assert.Throws<InvalidOperationException>(() => MoveIn.CheckFolder(Path.GetPathRoot(_root)));
        Assert.Throws<InvalidOperationException>(() => MoveIn.CheckFolder(Paths.Servers));
        Assert.Throws<InvalidOperationException>(() => MoveIn.CheckFolder("server"));
    }

    [Fact]
    public async Task AFolderIsCopiedAndTheOriginalStays()
    {
        var save = Path.Combine(_root, "My world");
        Directory.CreateDirectory(Path.Combine(save, "region"));
        File.WriteAllBytes(Path.Combine(save, "level.dat"), Level("26.2-snapshot-3", "My world", true));
        File.WriteAllText(Path.Combine(save, "region", "r.0.0.mca"), "chunks");
        var f = await MoveIn.LookAsync(MoveIn.CheckFolder(save));
        Assert.True(f.Worlds[0].Snapshot);
        Assert.Null(f.Worlds[0].McVersion);
        var dir = await MoveAsync(Ask(f, "26.2"));
        Assert.True(File.Exists(Path.Combine(dir, "world", "region", "r.0.0.mca")));
        Assert.True(File.Exists(Path.Combine(save, "level.dat")));

        var other = await MoveIn.LookAsync(save);
        MoveIn.Forget(other.Id);
        Assert.Throws<InvalidOperationException>(() => MoveIn.Check(Ask(other, "26.2")));
    }

    [Theory]
    [InlineData("settings:\n  \"restart\\x2dscript\": calc\n")]
    [InlineData("settings: {restart-script: calc}\n")]
    [InlineData("settings: &a\n  x: 1\n")]
    public void SettingsThatHideSomethingAreLeftOut(string yaml)
    {
        File.WriteAllText(Path.Combine(_root, "spigot.yml"), yaml);
        Assert.Single(MoveIn.Tame(_root));
        Assert.False(File.Exists(Path.Combine(_root, "spigot.yml")));
    }

    [Theory]
    [InlineData("settings:\r\n  restart-script : calc\r\n  debug: false\r\n", "settings:\n  debug: false\n")]
    [InlineData("settings:\n  'restart-script': calc", "settings:\n")]
    [InlineData("settings:\n  bungeecord:\n    yes\n", "settings:\n  bungeecord:\n    false\n")]
    public void RestartScriptsAndProxiesDontMoveIn(string yaml, string left)
    {
        File.WriteAllText(Path.Combine(_root, "spigot.yml"), yaml);
        MoveIn.Tame(_root);
        Assert.Equal(left, File.ReadAllText(Path.Combine(_root, "spigot.yml")));
    }

    [Fact]
    public void DamagedLevelFilesAreJustUnknown()
    {
        var good = new GZipStream(new MemoryStream(Level("1.21")), CompressionMode.Decompress);
        var plain = new MemoryStream();
        good.CopyTo(plain);
        for (var cut = 0; cut < plain.Length; cut += 7)
        {
            using (var gz = new GZipStream(File.Create(Path.Combine(_root, "level.dat")), CompressionLevel.Fastest)) gz.Write(plain.ToArray(), 0, cut);
            Assert.Null(LevelDat.Read(_root).McVersion);
        }
        // Lists in lists in lists: must stop, not run out of stack.
        using (var gz = new GZipStream(File.Create(Path.Combine(_root, "level.dat")), CompressionLevel.Fastest))
        {
            gz.Write([10, 0, 0, 9, 0, 0]);
            for (var i = 0; i < 200_000; i++) gz.Write([9, 0, 0, 0, 1]);
        }
        Assert.Null(LevelDat.Read(_root).Name);
    }
}

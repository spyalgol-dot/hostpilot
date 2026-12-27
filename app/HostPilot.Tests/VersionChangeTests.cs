using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Another Minecraft version on a server that already exists, the way back, and copying a server.</summary>
[Collection("SafeChange.TryStart")] // the classes that stand in for Java take turns
public sealed class VersionChangeTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-version-").FullName;
    readonly ServerInstance _s;
    readonly Func<ServerInstance, CancellationToken, Task<SafeChange.Outcome>> _tryStart = SafeChange.TryStart;

    sealed class Quiet : IProgress<string> { public void Report(string value) { } }

    public VersionChangeTests()
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(dir);
        void Put(string file, string text)
        {
            var path = Path.Combine(dir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        Put("server.properties", "level-name=world\nserver-port=25565\nmotd=Test\nrcon.password=secret\n");
        Put("world/level.dat", "built before");
        Put("server.jar", "old program");
        Put("libraries/a/old.jar", "old library");
        Put("user_jvm_args.txt", "-Dmine=1");
        Put("mods/good-1.jar", "good 1");
        Put("mods/late-1.jar", "late 1");
        Put("mods/hostpilot-link-1+1.21.4.jar", "link");
        Put("logs/latest.log", "log");
        Put(".hostpilot/new-program/server.jar", "new program");
        Put(".hostpilot/new-program/libraries/b/new.jar", "new library");
        Put(".hostpilot/new-program/run.bat", "run");
        Put(".hostpilot/new-program/user_jvm_args.txt", "");
        Put(".hostpilot/mod-updates/good-2.jar", "good 2");
        new ServerConfig { Name = "Test", McVersion = "1.21.4", Loader = "neoforge", LoaderVersion = "21.4.1", LaunchArgs = ["@old", "nogui"], LinkToken = "token", DiscordWebhook = "hook", PublicAddress = "me.example" }.Save(dir);
        _s = new ServerInstance(dir, new Hub());
    }

    public void Dispose()
    {
        SafeChange.TryStart = _tryStart;
        if (Directory.Exists(Backups.Dir(_s))) Directory.Delete(Backups.Dir(_s), true);
        Directory.Delete(_root, true);
    }

    string Read(string file) => File.ReadAllText(Path.Combine(_s.Dir, file));
    bool Has(string file) => Path.Exists(Path.Combine(_s.Dir, file));

    Task<string> Swap() => VersionChange.SwapAsync(_s, "1.21.8", new("21.8.3", ["@new", "nogui"]),
        [new("Good", "good-1.jar", "good-2.jar", "1", "2")], ["late-1.jar"], new Quiet(), default);

    [Fact]
    public async Task PutsTheNewProgramAndModsInPlace()
    {
        SafeChange.TryStart = (_, _) => Task.FromResult(SafeChange.Outcome.Works);
        await Swap();
        Assert.Equal("new program", Read("server.jar"));
        Assert.True(Has("libraries/b/new.jar") && !Has("libraries/a")); // the old version's libraries would only confuse it
        Assert.Equal("-Dmine=1", Read("user_jvm_args.txt"));
        Assert.True(Has("mods/good-2.jar") && !Has("mods/good-1.jar") && Has("mods/late-1.jar.disabled") && !Has("mods/late-1.jar"));
        Assert.False(Has("mods/hostpilot-link-1+1.21.4.jar"));
        Assert.Equal("built before", Read("world/level.dat"));
        Assert.Equal(("1.21.8", "21.8.3", "@new"), (_s.Config.McVersion, _s.Config.LoaderVersion, _s.Config.LaunchArgs[0]));
        Assert.Null(ModUpdates.Last(_s)); // the old mods don't fit this version, so there's no undo for them
    }

    [Fact]
    public async Task GoesBackCompletelyWhenItCrashes()
    {
        SafeChange.TryStart = (s, _) =>
        {
            File.WriteAllText(Path.Combine(s.Dir, "world", "level.dat"), "converted");
            return Task.FromResult(SafeChange.Outcome.Crashed);
        };
        await Assert.ThrowsAsync<InvalidOperationException>(Swap);
        Assert.Equal("old program", Read("server.jar"));
        Assert.True(Has("libraries/a/old.jar") && !Has("libraries/b") && !Has("run.bat"));
        Assert.True(Has("mods/good-1.jar") && Has("mods/late-1.jar") && !Has("mods/good-2.jar") && Has("mods/hostpilot-link-1+1.21.4.jar"));
        Assert.Equal("built before", Read("world/level.dat"));
        Assert.Equal(("1.21.4", "21.4.1", "@old"), (_s.Config.McVersion, _s.Config.LoaderVersion, _s.Config.LaunchArgs[0]));
        Assert.False(_s.Changing);
    }

    [Fact]
    public async Task GoesBackWhenItFailsHalfway()
    {
        Directory.Delete(Path.Combine(_s.Dir, ".hostpilot", "mod-updates"), true); // the program is in, then the mods aren't there
        await Assert.ThrowsAnyAsync<IOException>(Swap);
        Assert.Equal("old program", Read("server.jar"));
        Assert.True(Has("libraries/a/old.jar") && Has("mods/good-1.jar"));
        Assert.Equal("1.21.4", _s.Config.McVersion);
    }

    static Mods.Installed Mod(string id, bool on = true) => new(id + (on ? ".jar" : ".jar.disabled"), on, id, id, "1", "server", 1, "sha-" + id);
    static JsonObject Version(string id, string project, string mc, params string[] needs) => new()
    {
        ["id"] = id, ["project_id"] = project, ["version_number"] = id, ["game_versions"] = new JsonArray(mc),
        ["dependencies"] = new JsonArray(needs.Select(n => (JsonNode)new JsonObject { ["project_id"] = n, ["dependency_type"] = "required" }).ToArray()),
    };

    [Fact]
    public void SaysWhatHappensToEachMod()
    {
        List<Mods.Installed> mods = [Mod("lib"), Mod("needs-lib"), Mod("fresh"), Mod("wide"), Mod("own"), Mod("asleep", false)];
        var current = new JsonObject
        {
            ["sha-lib"] = Version("lib1", "LIB", "1.21.4"), ["sha-needs-lib"] = Version("n1", "N", "1.21.4"), ["sha-fresh"] = Version("f1", "F", "1.21.4"),
            ["sha-wide"] = Version("w1", "W", "1.21.8"), ["sha-asleep"] = Version("a1", "A", "1.21.4"),
        };
        var latest = new JsonObject { ["sha-needs-lib"] = Version("n2", "N", "1.21.8", "LIB"), ["sha-fresh"] = Version("f2", "F", "1.21.8"), ["sha-wide"] = Version("w1", "W", "1.21.8") };
        var on = VersionChange.Decide(mods, current, latest, "1.21.8", plugins: false);
        Assert.Equal("missing missing new same unknown missing", string.Join(" ", on.Select(a => a.State)));
        Assert.Equal("lib", on[1].Needs); // it has a version itself, but not without its library
        Assert.Equal("f2", on[2].Version);
        Assert.Equal("lib.jar needs-lib.jar own.jar", string.Join(" ", on.Where(a => a.Off).Select(a => a.File)));
        Assert.DoesNotContain(VersionChange.Decide(mods, current, latest, "1.21.8", plugins: true), a => a.Off);
    }

    [Fact]
    public void NeverOffersAnOlderVersionThanTheWorld()
    {
        string[] all = ["26.1", "1.21.8", "1.21.4", "1.20.1"];
        Assert.Equal("26.1 1.21.8", string.Join(" ", VersionChange.Offer(all, "1.21.4", "1.21.4", "vanilla")));
        Assert.Equal("26.1 1.21.8 1.21.4", string.Join(" ", VersionChange.Offer(all, "1.21.4", "1.21.4", "paper"))); // its newest build
        Assert.Equal("26.1 1.21.8 1.20.1", string.Join(" ", VersionChange.Offer(all, "1.21.4", null, "vanilla"))); // no world yet
        Assert.Equal("1.21.4", VersionChange.Oldest(_s)); // a world it can't read: then the server's own version
    }

    [Theory]
    [InlineData("smp-backup", "SMP", "backup")]
    [InlineData("SMP - Copy", "SMP", "copy")]
    [InlineData("smp_backup_2026", "SMP", "backup")]
    [InlineData("smp - Kopie", "SMP", "copy")]
    [InlineData("smp-2", "SMP", null)]
    [InlineData("copycats", "Cats", null)] // a word with "copy" in it isn't one
    [InlineData("backup-smp", "Backup SMP", null)] // its name says it already
    public void TellsCopiesMadeByHandByTheirFolder(string folder, string name, string? kind) =>
        Assert.Equal(kind, ServerCopy.Kind(folder, new ServerConfig { Name = name }));

    [Fact]
    public async Task CopiesAServerWithoutItsTiesToTheOutside()
    {
        var mgr = new ServerManager(new Hub());
        var id = await ServerCopy.RunAsync(mgr, _s, " Test two ", new Quiet());
        var copy = mgr.Get(id);
        try
        {
            Assert.Equal("Test two", copy.Config.Name);
            Assert.Equal("built before", File.ReadAllText(Path.Combine(copy.Dir, "world", "level.dat")));
            Assert.True(File.Exists(Path.Combine(copy.Dir, "libraries", "a", "old.jar")));
            Assert.False(Directory.Exists(Path.Combine(copy.Dir, "logs")) || Directory.Exists(Path.Combine(copy.Dir, ".hostpilot")));
            Assert.Equal((null, null, null), (copy.Config.LinkToken, copy.Config.DiscordWebhook, copy.Config.PublicAddress));
            Assert.Equal("Test two", copy.Props().Get("motd"));
            Assert.Equal(("Test", "copy"), (copy.Config.CopyOf, ServerCopy.Kind(copy.Id, copy.Config)));
            Assert.NotEqual("secret", copy.Props().Get("rcon.password"));
            Assert.Equal(("Test", "token"), (_s.Config.Name, _s.Config.LinkToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => ServerCopy.RunAsync(mgr, _s, "test TWO", new Quiet()));
        }
        finally { Directory.Delete(copy.Dir, true); }
    }
}

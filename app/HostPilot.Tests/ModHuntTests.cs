using System.IO.Compression;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>"Which mod is it?": the search by halves, what mods say they need, and the copy it runs on.</summary>
[Collection("SafeChange.TryStart")] // the classes that stand in for Java take turns
public sealed class ModHuntTests : IDisposable
{
    readonly Func<ServerInstance, CancellationToken, Task<SafeChange.Outcome>> _tryStart = SafeChange.TryStart;
    readonly Func<long> _freeMb = ModUpdates.FreeMb;
    readonly ServerManager _mgr = new(new Hub());
    readonly ServerInstance _s;
    readonly List<string> _lines = [];

    sealed class Lines(List<string> to) : IProgress<string> { public void Report(string value) { lock (to) to.Add(value); } }

    public ModHuntTests()
    {
        var dir = Paths.NewServerDir($"hunt-{Guid.NewGuid():n}");
        Directory.CreateDirectory(Path.Combine(dir, "world", "region"));
        Directory.CreateDirectory(Path.Combine(dir, "hostpilot-scripts"));
        File.WriteAllText(Path.Combine(dir, "server.properties"), "level-name=world\nserver-port=25901\n");
        File.WriteAllText(Path.Combine(dir, "world", "level.dat"), "built before");
        File.WriteAllText(Path.Combine(dir, "hostpilot-scripts", "a.js"), "server.say('hi')");
        new ServerConfig { Name = Path.GetFileName(dir), McVersion = "1.21.4", Loader = "fabric" }.Save(dir);
        _s = _mgr.Add(dir);
    }

    public void Dispose()
    {
        (SafeChange.TryStart, ModUpdates.FreeMb) = (_tryStart, _freeMb);
        foreach (var d in Directory.GetDirectories(Paths.Servers, "hunt-*")) Directory.Delete(d, true);
    }

    void Jar(string id, string depends = "", string? inside = null, string folder = "mods")
    {
        Directory.CreateDirectory(Path.Combine(_s.Dir, folder));
        using var zip = ZipFile.Open(Path.Combine(_s.Dir, folder, id + ".jar"), ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open())) w.Write($$"""{"depends":{ {{depends}} },"id":"{{id}}","name":"{{id}}","version":"1"}""");
        if (inside == null) return;
        using var to = zip.CreateEntry("META-INF/jars/inner.jar").Open();
        using var inner = new ZipArchive(to, ZipArchiveMode.Create);
        using var x = new StreamWriter(inner.CreateEntry("fabric.mod.json").Open());
        x.Write($$"""{"id":"{{inside}}","version":"1"}""");
    }

    static ModHunt.Part Part(string id, params string[] needs) => new(id + ".jar", id, [id], [.. needs]);
    static string Names(IEnumerable<ModHunt.Part> p) => string.Join(" ", p.Select(x => x.Name));

    /// <summary>Runs the search over mods a00…, where <paramref name="crash"/> says which sets crash. Every set must have what it needs.</summary>
    static async Task<(string found, bool works, string? why, int tries)> Search(List<ModHunt.Part> mods, Func<HashSet<string>, bool> crash)
    {
        var tries = 0;
        var (found, works, why) = await ModHunt.SearchAsync(ModHunt.Order(mods), on =>
        {
            tries++;
            var ids = on.Select(p => p.Name).ToHashSet();
            Assert.True(on.All(p => p.Needs.All(ids.Contains)), "a mod ran without what it needs");
            return Task.FromResult(crash(ids));
        });
        return (string.Join(", ", found.Select(f => string.Join("+", f.Suspects.Select(x => x.Name)))), works, why, tries);
    }

    static List<ModHunt.Part> Many(int count) => [.. Enumerable.Range(0, count).Select(i => Part($"a{i:00}", i % 7 == 3 ? [$"a{i / 2:00}"] : []))];

    [Theory]
    [InlineData("a00")]
    [InlineData("a42")]
    [InlineData("a99")]
    public async Task OneBadModOfAHundredTakesAFewStarts(string bad)
    {
        var (found, works, _, tries) = await Search(Many(100), on => on.Contains(bad));
        Assert.Equal(bad, found);
        Assert.True(works);
        Assert.True(tries <= 12, $"{tries} starts");
    }

    [Fact]
    public async Task TwoThatOnlyCrashTogetherAreBothNamed()
    {
        var (found, works, _, tries) = await Search(Many(60), on => on.Contains("a10") && on.Contains("a52"));
        Assert.Equal("a52+a10", found);
        Assert.True(works);
        Assert.True(tries <= 20, $"{tries} starts");
    }

    [Fact]
    public async Task TwoCulpritsAreBothFound()
    {
        var (found, works, _, _) = await Search(Many(30), on => on.Contains("a05") || on.Contains("a20"));
        Assert.Equal("a05, a20", found);
        Assert.True(works);
    }

    [Fact]
    public async Task SaysWhenItsNoMod()
    {
        Assert.Contains("start together", (await Search(Many(5), _ => false)).why);
        Assert.Contains("none of them", (await Search(Many(5), _ => true)).why);
    }

    [Fact]
    public void WhatNeedsAModGoesOffWithIt()
    {
        var list = ModHunt.Order([Part("zoo", "lib"), Part("lib"), Part("alone"), Part("more", "zoo")]);
        Assert.Equal("alone lib zoo more", Names(list));
        Assert.Equal("alone", Names(ModHunt.Without(list, list[1])));
        Assert.Equal("alone lib", Names(ModHunt.Without(list, list[2])));
        Assert.Equal(2, ModHunt.Order([Part("a", "b"), Part("b", "a")]).Count); // a circle ends too
    }

    [Fact]
    public void ReadsWhatJarsNeedAndBring()
    {
        Jar("api", inside: "api-events");
        Jar("mod", """ "api-events":"*", "minecraft":"1.21.4", "java":">=21" """);
        var parts = ModHunt.Read(_s);
        Assert.Equal("api api-events", string.Join(" ", parts.First(p => p.Name == "api").Gives.Order()));
        Assert.Equal("api-events", string.Join(" ", parts.First(p => p.Name == "mod").Needs));
        var (gives, needs) = (new HashSet<string>(), new HashSet<string>());
        ModHunt.Toml("""
            modLoader="javafml"
            [[mods]] #mandatory
            modId="zoo"
            [[dependencies.zoo]]
                modId="lib" #mandatory
                mandatory=true
            [[dependencies.zoo]]
                modId="maybe"
                type="optional"
            [[dependencies.zoo]]
                modId = 'also'
                type = "required"
            """, gives, needs);
        Assert.Equal("zoo", string.Join(" ", gives));
        Assert.Equal("also lib", string.Join(" ", needs.Order()));
    }

    [Fact]
    public async Task HuntsOnACopyAndLeavesTheServerAlone()
    {
        Jar("lib");
        Jar("good");
        Jar("bad", """ "lib":"*" """);
        Jar("friend", """ "bad":"*" """);
        ServerInstance? copy = null;
        SafeChange.TryStart = (t, _) =>
        {
            copy = t;
            Assert.NotEqual(_s.Id, t.Id);
            Assert.True(t.Config.Trial);
            Assert.False(File.Exists(Path.Combine(t.Dir, "world", "level.dat")), "the world came along");
            Assert.False(Directory.Exists(Path.Combine(t.Dir, "hostpilot-scripts")), "the scripts came along");
            Assert.NotEqual(25901, t.Port);
            return Task.FromResult(File.Exists(Path.Combine(t.Dir, "mods", "bad.jar")) ? SafeChange.Outcome.Crashed : SafeChange.Outcome.Works);
        };
        Assert.Contains("bad", await ModHunt.RunAsync(_mgr, _s, new Lines(_lines)));
        Assert.False(Directory.Exists(copy!.Dir), "the copy is still there");
        Assert.DoesNotContain(_mgr.All, x => x.Config.Trial);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(_s.Dir, "mods"), "*.jar").Length);
        Assert.Equal("built before", File.ReadAllText(Path.Combine(_s.Dir, "world", "level.dat")));

        var x = ModHunt.Last(_s)!.Findings[0].Suspects[0];
        Assert.Equal("bad.jar", x.File);
        Assert.Equal("friend", string.Join(" ", x.Also));
        Assert.Throws<InvalidOperationException>(() => ModHunt.SwitchOff(_s, ["good.jar"]));
        Assert.Throws<InvalidOperationException>(() => ModHunt.SwitchOff(_s, ["../server.properties"]));
        ModHunt.SwitchOff(_s, ["bad.jar"]);
        Assert.Equal("bad.jar.disabled friend.jar.disabled good.jar lib.jar", string.Join(" ", Directory.GetFiles(Path.Combine(_s.Dir, "mods")).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        Assert.Null(ModHunt.Last(_s));
    }

    [Fact]
    public async Task StoppingItLeavesNoCopy()
    {
        Jar("one");
        Jar("two");
        SafeChange.TryStart = async (_, ct) =>
        {
            ModHunt.Stop(_s);
            await Task.Delay(Timeout.Infinite, ct);
            return SafeChange.Outcome.Works;
        };
        Assert.StartsWith("Stopped", await ModHunt.RunAsync(_mgr, _s, new Lines(_lines)));
        Assert.DoesNotContain(_mgr.All, x => x.Config.Trial);
        Assert.False(ModHunt.Running(_s));
    }

    [Fact]
    public async Task AnUpdateThatCrashesACopyStaysOffTheServer()
    {
        Jar("mod-1");
        Jar("mod-2", folder: ".hostpilot/mod-updates");
        List<ModUpdates.Swap> swaps = [new("mod", "mod-1.jar", "mod-2.jar", "1", "2")];
        ModUpdates.FreeMb = () => 64_000;
        var outcome = SafeChange.Outcome.Crashed;
        SafeChange.TryStart = (t, _) =>
        {
            Assert.Equal("mod-2.jar", string.Join(" ", Directory.GetFiles(Path.Combine(t.Dir, "mods")).Select(Path.GetFileName)));
            return Task.FromResult(outcome);
        };
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => ModUpdates.OnACopyAsync(_mgr, _s, swaps, new Lines(_lines), default));
        Assert.Contains("nothing was changed on yours", e.Message);
        outcome = SafeChange.Outcome.Works;
        await ModUpdates.OnACopyAsync(_mgr, _s, swaps, new Lines(_lines), default);
        Assert.True(File.Exists(Path.Combine(_s.Dir, "mods", "mod-1.jar")));

        ModUpdates.FreeMb = () => 100; // no room for two servers: no copy, and the usual way goes on
        SafeChange.TryStart = (_, _) => throw new InvalidOperationException("started anyway");
        await ModUpdates.OnACopyAsync(_mgr, _s, swaps, new Lines(_lines), default);
        Assert.DoesNotContain(_mgr.All, x => x.Config.Trial);
    }

    [Fact]
    public void OnlyTestCopiesAreDiscarded()
    {
        Assert.Throws<InvalidOperationException>(() => _mgr.Discard(_s.Id));
        Assert.True(Directory.Exists(_s.Dir));
        var c = ServerConfig.Load(_s.Dir);
        c.Trial = true;
        ServerCopy.Settle(c, _s.Dir, "Mine now", 25902, "x");
        Assert.False(c.Trial); // a copy of a test copy is the host's own
    }
}

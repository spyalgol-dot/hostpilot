using System.IO.Compression;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Ready-made servers, data packs and the resource pack.</summary>
public sealed class TemplateTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-templates-").FullName;
    readonly ServerInstance _s;

    public TemplateTests()
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(Path.Combine(dir, "world"));
        File.WriteAllText(Path.Combine(dir, "server.properties"), "level-name=world\n");
        new ServerConfig { Name = "Test", McVersion = "1.21.4", Loader = "fabric" }.Save(dir);
        _s = new ServerInstance(dir, new Hub());
    }

    public void Dispose()
    {
        var backups = Path.Combine(Paths.Backups, _s.Id);
        if (Directory.Exists(backups)) Directory.Delete(backups, true);
        Directory.Delete(_root, true);
    }

    string Zip(string name, params (string entry, string text)[] files)
    {
        var path = Path.Combine(_root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in files)
        {
            using var w = new StreamWriter(zip.CreateEntry(entry).Open());
            w.Write(text);
        }
        return path;
    }

    [Fact]
    public void EveryTemplatePointsAtThingsThatExist()
    {
        foreach (var t in Templates.All)
        {
            Assert.NotNull(ServerTypes.Find(t.Loader));
            foreach (var script in t.Scripts) Assert.Contains(script, ScriptTemplates.All.Select(x => x.Id));
            Assert.True(t.About.Length < 130 && t.RamMb >= 2048);
        }
        Assert.Equal(Templates.All.Length, Templates.All.Select(t => t.Id).Distinct().Count());
        Assert.Throws<InvalidOperationException>(() => Templates.Get("nope"));
    }

    [Fact]
    public void SuggestsTheNewestVersionThatHasTheMost()
    {
        var fit = Templates.Fit(["26.3", "1.21.11", "1.21.4"],
            [("A", ["1.21.4", "1.21.11"]), ("B", ["1.21.4", "1.21.11", "26.3"]), ("Unknown", null)]);
        Assert.Equal("1.21.11", fit.Best);
        Assert.Equal("A", string.Join(",", fit.Missing["26.3"]));
        Assert.Equal(0, fit.Missing["1.21.4"].Count);
        Assert.Equal("26.3", Templates.Fit(["26.3", "1.21.11"], []).Best);
    }

    [Fact]
    public void SettingsGoOverTheUsualOnes()
    {
        var props = PropertiesFile.Parse("difficulty=easy\nmotd=Hi\n");
        Templates.Apply(Templates.Get("hardcore"), props);
        Assert.Equal("true", props.Get("hardcore"));
        Assert.Equal("hard", props.Get("difficulty"));
        Assert.Equal("Hi", props.Get("motd"));
    }

    [Fact]
    public async Task FillingAddsTheScriptsAndSleep()
    {
        await Templates.FillAsync(_s, Templates.Get("party"), new Progress<string>());
        Assert.True(File.Exists(Path.Combine(_s.Dir, "hostpilot-scripts", "death-swap.js")));
        Assert.Equal(15, new ServerInstance(_s.Dir, new Hub()).Config.SleepAfterMinutes);
    }

    [Fact]
    public void DataPacksCanBeAddedSwitchedOffAndRemoved()
    {
        var zip = Zip("Cool pack.zip", ("pack.mcmeta", """{"pack":{"description":["§aNew ",{"text":"towns"}]}}"""), ("data/x/y.json", "{}"));
        Packs.Add(_s, zip, new Progress<string>());
        var p = Packs.List(_s)[0];
        Assert.Equal("Cool pack", p.Name);
        Assert.Equal("New towns", p.About);
        Assert.True(p.Enabled);

        Packs.SetEnabled(_s, p.File, false);
        Assert.False(Packs.List(_s)[0].Enabled);
        Assert.False(File.Exists(Path.Combine(_s.WorldDir, "datapacks", p.File)));
        Packs.SetEnabled(_s, p.File, true);
        Packs.Remove(_s, p.File);
        Assert.Equal(0, Packs.List(_s).Count);
        Assert.Equal(1, Directory.GetFiles(Path.Combine(Paths.Backups, _s.Id, "removed-packs")).Length);
        Assert.Throws<InvalidOperationException>(() => Packs.Remove(_s, "../server.properties"));
        Assert.Throws<InvalidOperationException>(() => Packs.Remove(_s, ".."));
    }

    [Fact]
    public void AFolderPackWorksTooAndOtherFoldersAreLeftOut()
    {
        Directory.CreateDirectory(Path.Combine(_s.WorldDir, "datapacks", "mine"));
        Directory.CreateDirectory(Path.Combine(_s.WorldDir, "datapacks", "notes"));
        File.WriteAllText(Path.Combine(_s.WorldDir, "datapacks", "mine", "pack.mcmeta"), """{"pack":{"description":"Mine"}}""");
        Assert.Equal("mine", string.Join(",", Packs.List(_s).Select(p => p.Name)));
        Packs.SetEnabled(_s, "mine", false);
        Packs.Remove(_s, "mine");
        Assert.Equal(0, Packs.List(_s).Count);
    }

    [Fact]
    public void WrongZipsAreRefusedWithAReason()
    {
        string Why(string zip) => Assert.Throws<InvalidOperationException>(() => Packs.Add(_s, zip, new Progress<string>())).Message;
        Assert.Contains("no pack.mcmeta", Why(Zip("a.zip", ("readme.txt", "x"))));
        Assert.Contains("in a folder inside", Why(Zip("b.zip", ("inner/pack.mcmeta", "{}"), ("inner/data/x.json", "{}"))));
        Assert.Contains("resource pack", Why(Zip("c.zip", ("pack.mcmeta", "{}"), ("assets/x.png", ""))));
        var no = Path.Combine(_root, "d.zip");
        File.WriteAllText(no, "not a zip");
        Assert.Contains("can read", Why(no));
        Assert.Equal(0, Packs.List(_s).Count);
    }

    [Fact]
    public void TheResourcePackSettingReadsBackAndClears()
    {
        File.WriteAllText(Path.Combine(_s.Dir, "server.properties"),
            "resource-pack=https\\://example.com/p.zip\nrequire-resource-pack=true\nresource-pack-prompt={\"text\":\"Looks nice\"}\n");
        var look = Packs.Resource(_s);
        Assert.Equal("https://example.com/p.zip", look.Url);
        Assert.True(look.Required);
        Assert.Equal("Looks nice", look.Prompt);
        Packs.ClearResource(_s);
        Assert.Null(Packs.Resource(_s).Url);
        Assert.False(Packs.Resource(_s).Required);
    }

    /// <summary>Asks Modrinth whether every part of every ready-made server really exists there.</summary>
    [LiveFact]
    public async Task EveryPartIsOnModrinth()
    {
        foreach (var t in Templates.All)
        {
            foreach (var p in t.Parts)
                Assert.True((await Modrinth.GameVersionsAsync(p.Slug, p.DataPack ? ["datapack"] : ServerTypes.Get(t.Loader).ModrinthLoaders)).Count > 0, p.Slug);
            if (t.Pack != null) Assert.True(await Modrinth.LatestVersionAsync(t.Pack, "", ["fabric", "neoforge", "forge"]) != null, t.Pack);
            else Console.WriteLine($"{t.Id}: {(await Templates.FitAsync(t.Id)).Best}");
        }
    }
}

/// <summary>Like <see cref="LiveTheoryAttribute"/>, for a test without parameters.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("HOSTPILOT_LIVE") != "1") Skip = "Asks Modrinth; set HOSTPILOT_LIVE=1 to run it.";
    }
}

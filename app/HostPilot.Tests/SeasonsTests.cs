using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Seasons: a fresh world, and the old one stays in one piece.</summary>
public sealed class SeasonsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-seasons-").FullName;
    readonly ServerManager _mgr = new(new Hub());
    readonly ServerInstance _s;
    readonly List<string> _copies = [];
    sealed class Quiet : IProgress<string> { public void Report(string value) { } }

    public SeasonsTests()
    {
        var dir = Path.Combine(_root, "Survival" + Guid.NewGuid().ToString("n")[..6]);
        Put(dir, "world/level.dat", "one");
        Put(dir, "world/region/r.0.0.mca", "homes");
        Put(dir, "world/datapacks/more.zip", "pack");
        Put(dir, "world_nether/DIM-1/region/r.0.0.mca", "nether");
        Put(dir, "server.properties", "level-name=world\nlevel-seed=old\nserver-port=25565\n");
        Put(dir, "whitelist.json", "[]");
        Put(dir, ".hostpilot/leaderboards.json", "{}");
        new ServerConfig { Name = "Survival", McVersion = "1.21.4", Loader = "paper" }.Save(dir);
        _s = _mgr.Add(dir);
        var t = DateTime.UtcNow.AddDays(-3);
        foreach (var (who, minutes) in new[] { ("Rob", 90), ("Mia", 30) })
        {
            _s.Story.Add(new(t, StoryNotes.Join, who));
            _s.Story.Add(new(t.AddMinutes(minutes), StoryNotes.Leave, who));
        }
    }

    static void Put(string dir, string file, string text)
    {
        var path = Path.Combine(dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public void Dispose()
    {
        if (Directory.Exists(Backups.Dir(_s))) Directory.Delete(Backups.Dir(_s), true);
        foreach (var dir in _copies) Directory.Delete(dir, true);
        Directory.Delete(_root, true);
    }

    string? Text(string file) => File.Exists(Path.Combine(_s.Dir, file)) ? File.ReadAllText(Path.Combine(_s.Dir, file)) : null;
    JsonArray View() => JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Seasons.View(_s), Json.Opts))!.AsArray();

    [Fact]
    public async Task TheOldWorldIsBackedUpAndPutAwayInOnePiece()
    {
        Assert.Equal(1, (int)View()[0]!["n"]!);
        await Seasons.StartAsync(_s, " Back to\nthe islands ", "123", new Quiet());

        Assert.Contains("before-season", Assert.Single(Directory.GetFiles(Backups.Dir(_s), "*.hpb")));
        Assert.Null(Text("world/level.dat")); // the game makes the new one
        Assert.Null(Text("world/region/r.0.0.mca"));
        Assert.Equal("pack", Text("world/datapacks/more.zip")); // add-ons come along
        Assert.False(Directory.Exists(Path.Combine(_s.Dir, "world_nether", "DIM-1")));
        Assert.Equal("one", Text(".hostpilot/seasons/1/world/level.dat"));
        Assert.Equal("nether", Text(".hostpilot/seasons/1/world/DIM-1/region/r.0.0.mca"));
        Assert.Equal("123", _s.Props().Get("level-seed"));
        Assert.NotNull(Text("whitelist.json"));
        Assert.Null(Text(".hostpilot/leaderboards.json"));

        var (now, old) = (View()[0]!, View()[1]!);
        Assert.Equal((2, "Back tothe islands", true, 0), ((int)now["n"]!, (string)now["name"]!, (bool)now["now"]!, (int)now["chapters"]!));
        Assert.Equal((1, 1, 2, "Rob", true), ((int)old["n"]!, (int)old["chapters"]!, (int)old["players"]!, (string)old["most"]!, (bool)old["world"]!));

        // Nothing to put away before the new world was ever played.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Seasons.StartAsync(_s, "", "", new Quiet()));
    }

    [Fact]
    public async Task AVisitIsAServerOfItsOwnAndLeavesTheSeasonAlone()
    {
        await Seasons.StartAsync(_s, "", "", new Quiet());
        Put(_s.Dir, "world/level.dat", "two");
        Put(_s.Dir, "plugins/some.jar", "plugin");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Seasons.VisitAsync(_mgr, _s, 2, new Quiet())); // that's the one that's on
        var copy = _mgr.Get(await Seasons.VisitAsync(_mgr, _s, 1, new Quiet()));
        _copies.Add(copy.Dir);
        Assert.Equal("Survival, season 1", copy.Config.Name);
        Assert.Equal("one", File.ReadAllText(Path.Combine(copy.Dir, "world", "level.dat")));
        Assert.True(File.Exists(Path.Combine(copy.Dir, "world", "DIM-1", "region", "r.0.0.mca")));
        Assert.True(File.Exists(Path.Combine(copy.Dir, "plugins", "some.jar")));
        Assert.NotEqual("25565", copy.Props().Get("server-port"));
        Assert.Equal("two", Text("world/level.dat"));
        Assert.Equal("one", Text(".hostpilot/seasons/1/world/level.dat"));
        Assert.Equal(copy.Id, await Seasons.VisitAsync(_mgr, _s, 1, new Quiet())); // the second visit is the same server
    }

    [Fact]
    public async Task AFriendsTurnAndABadSeedChangeNothing()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Seasons.StartAsync(_s, "", new string('1', 65), new Quiet()));
        _s.SetTurn(new WorldTurn(new string('a', 32), false, "Rob", DateTime.UtcNow, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Seasons.StartAsync(_s, "", "", new Quiet()));
        Assert.Equal("one", Text("world/level.dat"));
        Assert.Single(Seasons.Read(_s));
    }
}

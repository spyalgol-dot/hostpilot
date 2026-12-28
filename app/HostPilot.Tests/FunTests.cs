using HostPilot.Core;
using Xunit;

namespace HostPilot.Tests;

/// <summary>Games started from the panel: ready-made scripts, run with a stand-in for the server.</summary>
public sealed class FunTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-fun-").FullName;
    readonly ServerInstance _s;
    readonly List<string> _ran = [];

    public FunTests()
    {
        Json.Write(Path.Combine(_dir, "hostpilot.json"), new ServerConfig { Name = "Survival", McVersion = "1.21.8", Loader = "fabric" });
        _s = new ServerInstance(_dir, new Hub());
    }
    public void Dispose() { _s.Scripts.Dispose(); Directory.Delete(_dir, true); }

    void Online(params string[] names) => _s.Scripts.Stand = (names, c => { lock (_ran) _ran.Add(c); return ""; });
    bool Said(string words) { lock (_ran) return _ran.Any(c => c.Contains(words)); }
    static void Eventually(Func<bool> done, string what)
    {
        for (var until = DateTime.UtcNow.AddSeconds(20); !done(); Thread.Sleep(20))
            if (DateTime.UtcNow > until) throw new Xunit.Sdk.XunitException($"Timed out waiting for: {what}");
    }
    static async Task<string> Why(Func<Task> f) => (await Assert.ThrowsAsync<InvalidOperationException>(f)).Message;

    [Fact]
    public async Task AGameStartsAndStopsFromThePanel()
    {
        Online("Ann", "Bob");
        await Fun.StartAsync(_s, "mayhem");
        Eventually(() => Said("Mayhem is on!"), "the start");
        Assert.True(Fun.List(_s).Single(g => g.Id == "mayhem").On);
        await Fun.StopAsync(_s, "mayhem");
        Assert.True(Said("Mayhem is over"));
    }

    [Fact]
    public async Task ItSaysWhyAGameCannotStart()
    {
        Assert.Equal("Start Survival first.", await Why(() => Fun.StartAsync(_s, "mayhem")));
        Online();
        Assert.Equal("Nobody is online to play.", await Why(() => Fun.StartAsync(_s, "mayhem")));
        Online("Ann", "Bob");
        Assert.Contains("at least 3 players", await Why(() => Fun.StartAsync(_s, "secret-roles")));
        Assert.Contains("on or off", await Why(() => Fun.StartAsync(_s, "bounties")));
        Assert.Equal("Pick one of the games.", await Why(() => Fun.StartAsync(_s, "../server")));
        Assert.Empty(Directory.Exists(_s.Scripts.Dir) ? Directory.GetFiles(_s.Scripts.Dir, "*.js") : []);
        // A second manhunt: what the script tells the host is the reason.
        await Fun.StartAsync(_s, "manhunt");
        Assert.Contains("already running", await Why(() => Fun.StartAsync(_s, "manhunt")));
    }

    [Fact]
    public async Task AScriptTheOwnerChangedStaysTheirs()
    {
        Directory.CreateDirectory(_s.Scripts.Dir);
        var file = Path.Combine(_s.Scripts.Dir, "mayhem.js");
        const string mine = "command('mayhem', () => server.say('My own mayhem'), { ownerOnly: true });";
        File.WriteAllText(file, mine);
        Online("Ann");
        Fun.Switch(_s, "mayhem", false);
        Assert.Contains("mayhem.js", _s.Config.DisabledScripts);
        await Fun.StartAsync(_s, "mayhem");
        Assert.DoesNotContain("mayhem.js", _s.Config.DisabledScripts);
        Assert.Equal(mine, File.ReadAllText(file));
        Eventually(() => Said("My own mayhem"), "the owner's version");
        File.WriteAllText(file, "// empty now");
        _s.Scripts.Reload("mayhem.js");
        Assert.Contains("no longer has !mayhem", await Why(() => Fun.StartAsync(_s, "mayhem")));
    }

    [Fact]
    public async Task AVoteNightHasSomethingToVoteForAndStartsIt()
    {
        Online("Ann", "Bob");
        await Fun.StartAsync(_s, "vote-night");
        Eventually(() => Said("1. Mayhem") && Said("Item race"), "the choices");
        Assert.All(new[] { "vote-night", "mayhem", "item-race" }, id => Assert.True(Fun.List(_s).Single(g => g.Id == id).On));
        // One script can use another's command, as the host.
        File.WriteAllText(Path.Combine(_s.Scripts.Dir, "t.js"), "command('go', () => server.command('mayhem')); store.set('all', server.commands);");
        _s.Scripts.Reload("t.js");
        Assert.NotNull(await _s.Scripts.AsHostAsync("go"));
        Eventually(() => Said("Mayhem is on!"), "mayhem from another script");
        Assert.Null(await _s.Scripts.AsHostAsync("nothing-like-it"));
    }

    [Fact]
    public void TheTrophyRoomShowsOnlyNamesAndTrophies()
    {
        _s.Scripts.Stored(all => all["trophies"] = System.Text.Json.Nodes.JsonNode.Parse("""
            { "Ann": { "won": { "owl": "2027-01-01", "duel": "2027-01-02" } }, "Bob": { "won": { "ouch": "2027-01-01", "<b>x</b>": "y" } },
              "<img src=x>": { "won": { "ouch": "1" } }, "Cy": { "won": {} }, "Di": 5 }
            """));
        var room = Fun.Trophies(_s);
        Assert.Equal(["Ann", "Bob"], room.Select(t => t.Name));
        Assert.Equal(["ouch"], room[1].Won);
        _s.Scripts.Stored(all => all["trophies"] = "nonsense");
        Assert.Empty(Fun.Trophies(_s));
    }
}

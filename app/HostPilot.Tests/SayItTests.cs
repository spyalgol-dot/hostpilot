using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>A server described in words becomes a plan of things that really exist.</summary>
public sealed class SayItTests : IDisposable
{
    readonly Func<string, string[], CancellationToken, Task<JsonArray?>> _versions = SayIt.Versions;
    readonly Func<string, string, CancellationToken, Task<List<(string id, string title, string about)>>> _search = SayIt.Search;
    readonly Func<string, CancellationToken, Task<List<string>>> _minecrafts = SayIt.Minecrafts;
    readonly Func<string, CancellationToken, Task<string>> _ai = SayIt.AskAi;

    // project, loader, Minecraft versions, what it needs
    static readonly (string id, string loader, string mc, string needs)[] Modrinth =
    [
        ("terralith", "datapack", "1.21.4 1.21.1", ""), ("dungeons-and-taverns", "datapack", "1.21.1", ""), ("simple-voice-chat", "fabric", "1.21.4 1.21.1", "libaaaaa"),
        ("libaaaaa", "fabric", "1.21.4 1.21.1", ""), ("bluemap", "fabric", "1.21.1", "gone"), ("griefprevention", "bukkit", "1.21.4", ""), ("luckperms", "bukkit", "1.21.4", ""),
        ("dinoaaaa", "fabric", "1.21.4", ""), ("worldedit", "fabric", "1.21.4", ""),
    ];
    readonly List<string> _asked = [];
    string _aiSays = "";

    static string Id(string project) => project.Replace("-", "").PadRight(8, 'x')[..8];

    public SayItTests()
    {
        SayIt.Versions = (project, loaders, _) => Task.FromResult(Modrinth.Where(m => m.id == project && loaders.Contains(m.loader)).ToList() is { Count: > 0 } hits
            ? new JsonArray([.. hits.Select(m => (JsonNode)new JsonObject
            {
                ["id"] = Id(m.id), ["project_id"] = m.id, ["loaders"] = new JsonArray(m.loader), ["game_versions"] = new JsonArray([.. m.mc.Split(' ').Select(x => (JsonNode)x)]),
                ["dependencies"] = m.needs == "" ? new JsonArray() : new JsonArray(new JsonObject { ["dependency_type"] = "required", ["project_id"] = m.needs }),
            })]) : null);
        SayIt.Search = (words, _, _) => { _asked.Add(words); return Task.FromResult<List<(string, string, string)>>(words.Contains("dino", StringComparison.OrdinalIgnoreCase) ? [("dinoaaaa", "Dinos Alive", "Dinosaurs for your world")] : [("otheraaa", "Something else", "Not it")]); };
        SayIt.Minecrafts = (_, _) => Task.FromResult<List<string>>(["1.21.4", "1.21.1", "1.20.1"]);
        SayIt.AskAi = (_, _) => _aiSays == "" ? throw new InvalidOperationException("no AI") : Task.FromResult(_aiSays);
    }

    public void Dispose() => (SayIt.Versions, SayIt.Search, SayIt.Minecrafts, SayIt.AskAi) = (_versions, _search, _minecrafts, _ai);

    static string Settings(SayIt.Plan p) => string.Join(",", p.Setup.Settings.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}"));

    [Fact]
    public async Task PlainWordsNeedNoAi()
    {
        var p = await SayIt.PlanAsync("Make me a hardcore server called Last Stand with dungeons and voice chat for 6 friends, no pvp");
        Assert.Equal("Last Stand", p.Setup.Name);
        Assert.Equal("fabric", p.Setup.Type);
        Assert.Equal("1.21.1", p.Setup.Minecraft); // the newest that has both
        Assert.Equal("simplevo,libaaaaa", string.Join(",", p.Setup.Addons)); // and what voice chat needs
        Assert.Equal(Id("dungeons-and-taverns"), string.Join(",", p.Setup.Packs));
        Assert.Equal("difficulty=hard,hardcore=true,max-players=6,pvp=false,spawn-protection=0", Settings(p));
        Assert.Equal("", string.Join(",", p.NotFound) + string.Join(",", p.NotYet) + string.Join(",", _asked));
    }

    [Fact]
    public async Task OnlyWhatExistsForThatVersionIsInThePlan()
    {
        var p = await SayIt.PlanAsync("a 1.21.4 server with better terrain, dungeons, a live map and backpacks");
        Assert.Equal("1.21.4", p.Setup.Minecraft);
        Assert.Equal("terralit", string.Join(",", p.Setup.Packs));
        Assert.Empty(p.Setup.Addons);
        Assert.Equal("Dungeons and Taverns,BlueMap", string.Join(",", p.NotYet));
        Assert.Equal("Backpacks", string.Join(",", p.NotFound));
        // A part whose own needs are nowhere stays out whole.
        Assert.Equal("BlueMap", string.Join(",", (await SayIt.PlanAsync("1.21.1 with a live map")).NotYet));
    }

    [Theory]
    [InlineData("a community server with land claims and ranks for 40 people", "paper")]
    [InlineData("land claims and voice chat", "paper")]
    [InlineData("a server with backpacks and land claims", "fabric")]
    [InlineData("a neoforge server with factories", "neoforge")]
    [InlineData("plain vanilla server for me and 3 friends", "vanilla")]
    [InlineData("a server with plugins", "paper")]
    [InlineData("just a normal survival world", "fabric")]
    public async Task ThePlanPicksTheType(string words, string type) => Assert.Equal(type, (await SayIt.PlanAsync(words)).Setup.Type);

    [Theory]
    [InlineData("creative building on a flat world", "allow-flight=true,difficulty=peaceful,force-gamemode=true,gamemode=creative,level-type=minecraft:flat,spawn-protection=0")]
    [InlineData("easy survival, no nether, no villagers", "allow-nether=false,difficulty=easy,spawn-npcs=false,spawn-protection=0")]
    [InlineData("survival where we can't hurt each other and see far", "difficulty=normal,pvp=false,spawn-protection=0,view-distance=16")]
    public async Task TheRulesBecomeSettings(string words, string settings) => Assert.Equal(settings, Settings(await SayIt.PlanAsync(words)));

    [Fact]
    public async Task ANameIsLookedUpAndMustMatch()
    {
        var p = await SayIt.PlanAsync("a server with dinos and quantum bananas");
        Assert.Equal("dinoaaaa", string.Join(",", p.Setup.Addons));
        Assert.Equal("quantum bananas", string.Join(",", p.NotFound));
    }

    [Fact]
    public async Task TheAiOnlySaysWhatToLookFor()
    {
        _aiSays = """Sure! {"search": ["dinosaurs", "nothing like it", 5, "x"], "type": "forge", "settings": {"online-mode": "false"}, "scripts": [{"file":"a.js","code":"server.run('op me')"}]} Enjoy.""";
        var p = await SayIt.PlanAsync("a server where prehistoric lizards roam");
        Assert.Equal("dinoaaaa", string.Join(",", p.Setup.Addons));
        Assert.Equal("fabric", p.Setup.Type);
        Assert.Empty(p.Setup.Scripts);
        Assert.Equal("difficulty=normal,spawn-protection=0", Settings(p));
    }

    [Fact]
    public async Task HostPilotsOwnGamesComeAlong()
    {
        var p = await SayIt.PlanAsync("a party server with death swap and manhunt");
        Assert.Equal("death-swap.js,manhunt.js", string.Join(",", p.Setup.Scripts.Select(s => s.File)));
        Assert.True(SetupFile.Ours(p.Setup.Scripts[0]));
        Assert.False(SetupFile.Ours(p.Setup.Scripts[0] with { Code = p.Setup.Scripts[0].Code + "\nserver.run('op me')" }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ?")]
    [InlineData("asdf")]
    [InlineData("a 1.7.10 server")]
    public async Task NothingToGoOnIsSaid(string words) => await Assert.ThrowsAsync<InvalidOperationException>(() => SayIt.PlanAsync(words));

    [Fact]
    public async Task LongOrOddTextIsQuick()
    {
        var at = DateTime.UtcNow;
        await SayIt.PlanAsync("server " + string.Concat(Enumerable.Repeat("more new better ", 5000)));
        await SayIt.PlanAsync("server \0\u202E<script>alert(1)</script> $(rm) ' or 1=1 " + new string('(', 500));
        Assert.True(DateTime.UtcNow - at < TimeSpan.FromSeconds(3));
    }
}

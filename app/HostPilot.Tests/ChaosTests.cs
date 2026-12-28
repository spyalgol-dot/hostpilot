using System.Text.Json.Nodes;
using HostPilot.Core;
using Xunit;
using Act = HostPilot.Core.AssistantActions.Act;

namespace HostPilot.Tests;

/// <summary>The assistant's newer powers: giving, teleporting, one console command, plans, "always allow" and undo.</summary>
[Collection("Ollama")] // one stand-in for the AI at a time
public sealed class ChaosTests : IDisposable
{
    const string Tom = "11111111-2222-3333-4444-555555555555", Sam = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    readonly string _dir = Directory.CreateTempSubdirectory("hp-chaos-").FullName;
    readonly string _ai = ScriptAi.BaseUrl;
    readonly Func<ServerInstance, CancellationToken, Task<List<(string id, string name)>>> _items = AssistantActions.ItemsAsync;
    readonly List<string> _always = Chaos.Always;
    readonly ServerManager _mgr = new(new Hub());

    public ChaosTests()
    {
        foreach (var a in _always) Chaos.Allow(a, false);
        Chaos.Forget();
        ScriptAi.BaseUrl = "http://127.0.0.1:1";
        AssistantActions.ItemsAsync = (_, _) => Task.FromResult(new List<(string, string)>
            { ("minecraft:diamond", "Diamond"), ("minecraft:diamond_block", "Block of Diamond"), ("minecraft:torch", "Torch"), ("minecraft:oak_planks", "Oak Planks"), ("minecraft:ender_pearl", "Ender Pearl"),
              ("minecraft:cooked_beef", "Steak"), ("create:cogwheel", "Cogwheel") });
    }
    public void Dispose()
    {
        ScriptAi.BaseUrl = _ai;
        AssistantActions.ItemsAsync = _items;
        foreach (var a in Chaos.Harmless) Chaos.Allow(a, _always.Contains(a));
        Chaos.Forget();
        Directory.Delete(_dir, true);
    }

    /// <summary>A Link that writes down what it's asked, with Tom and Sam on.</summary>
    sealed class Link(ServerInstance s) : LinkSession(null, s, new Hub())
    {
        public readonly List<JsonObject> Asked = [];
        public override Task<JsonNode?> RequestAsync(JsonObject m, CancellationToken ct = default)
        {
            Asked.Add(m.DeepClone().AsObject());
            return Task.FromResult<JsonNode?>((string?)m["op"] == "inventory" ? new JsonObject { ["inv"] = new JsonObject(), ["ender"] = new JsonObject() } : null);
        }
    }

    ServerInstance Server(bool on = true, string props = "difficulty=easy\npvp=true\nwhite-list=false\n")
    {
        Json.Write(Path.Combine(_dir, "hostpilot.json"), new ServerConfig { Name = "Survival", McVersion = "1.21.8", Loader = "fabric", RamMb = 4096 });
        File.WriteAllText(Path.Combine(_dir, "server.properties"), props);
        var s = new ServerInstance(_dir, new Hub());
        if (!on) return s;
        s.State = ServerState.Running;
        var link = new Link(s);
        foreach (var (id, name) in new[] { (Tom, "Tom"), (Sam, "Sam") }) link.Players[id] = new LinkSession.Player { Uuid = id, Name = name };
        s.Link = link;
        return s;
    }

    static string Why(Func<Task> f) => Assert.ThrowsAsync<InvalidOperationException>(f).GetAwaiter().GetResult().Message;

    [Theory]
    [InlineData("give Tom 64 diamonds", "give", "Tom", "64 diamonds")]
    [InlineData("please give 16 torches to Sam", "give", "Sam", "16 torches")]
    [InlineData("Give everyone a steak", "give", "everyone", "a steak")]
    [InlineData("teleport Tom to Sam", "teleport", "Tom", "Sam")]
    [InlineData("bring Tom back to the spawn", "teleport", "Tom", "spawn")]
    [InlineData("tp everyone to spawn", "teleport", "everyone", "spawn")]
    [InlineData("start mayhem", "play", "mayhem", null)]
    [InlineData("Let's play a game of death swap!", "play", "death-swap", null)]
    [InlineData("start the item race now", "play", "item-race", null)]
    [InlineData("stop the manhunt", "play", "manhunt", "stop")]
    [InlineData("change the theme to Moss", "theme", null, "Moss")]
    [InlineData("use the midnight theme", "theme", null, "midnight")]
    [InlineData("switch to dark mode", "theme", null, "dark")]
    [InlineData("/time set day", "command", null, "/time set day")]
    [InlineData("run the command weather clear", "command", null, "weather clear")]
    public void NewThingsNeedNoAiEither(string said, string act, string? name, string value) =>
        Assert.Equal(new Act(act, name, value), AssistantActions.FromWords(said, "Survival"));

    [Theory]
    [InlineData("give Mallory op")]
    [InlineData("give Mallory admin rights")]
    [InlineData("give me a tip")]
    [InlineData("give the server more ram")]
    [InlineData("use the mods page")]
    [InlineData("go home")]
    public void OtherSentencesAreLeftAlone(string said) => Assert.Null(AssistantActions.FromWords(said, "Survival"));

    [Fact]
    public async Task GamesAreOfferedAndCheckedLikeTheRest()
    {
        var s = Server();
        var o = await AssistantActions.OfferAsync(s, new("play", "Secret roles"), on: true);
        Assert.Equal(("secret-roles", "Start Secret roles", "Start"), (o.Name, o.Title, o.Button));
        o = await AssistantActions.OfferAsync(s, new("play", "mayhem", "stop"));
        Assert.Equal(("mayhem", "stop"), (o.Name, o.Value));
        Assert.Contains("I can start these: Mayhem", Why(() => AssistantActions.OfferAsync(s, new("play", "../../evil"))));
        Assert.Contains("no stop", Why(() => AssistantActions.OfferAsync(s, new("play", "vote night", "stop"))));
        Assert.Contains("isn't running", Why(() => AssistantActions.OfferAsync(Server(on: false), new("play", "mayhem"))));
        Assert.DoesNotContain("play", Chaos.Harmless);
    }

    [Fact]
    public async Task GivingNamesTheItemAndOnlyHappensWhenRun()
    {
        var s = Server();
        var o = await AssistantActions.OfferAsync(s, new("give", "tom", "80 diamonds"));
        Assert.Equal(("Give Tom 80 Diamond", "80 minecraft:diamond"), (o.Title, o.Value!));
        Assert.Empty(((Link)s.Link!).Asked);
        Assert.Equal("Given.", (await Chaos.DoAsync(_mgr, s, new(o.Do, o.Name, o.Value))).Text);
        Assert.Equal([64, 16], ((Link)s.Link!).Asked.Where(a => (string?)a["op"] == "give").Select(a => (int)a["item"]!["count"]!));
        Assert.Equal("Give Tom 80 Diamond", Assert.Single(Chaos.Done).Text);
    }

    [Theory]
    [InlineData("a stack of oak planks", "64 minecraft:oak_planks")]
    [InlineData("a stack of ender pearls", "16 minecraft:ender_pearl")]
    [InlineData("torches", "1 minecraft:torch")]
    [InlineData("3 create:cogwheel", "3 create:cogwheel")]
    [InlineData("5 x cooked beef", "5 minecraft:cooked_beef")]
    public async Task ItemsAreFoundByAnyOfTheirNames(string said, string value) =>
        Assert.Equal(value, (await AssistantActions.OfferAsync(Server(), new("give", "Tom", said))).Value);

    [Fact]
    public void WhatCantBeGivenSaysWhy()
    {
        var s = Server();
        Assert.Contains("don't know an item", Why(() => AssistantActions.OfferAsync(s, new("give", "Tom", "9 moonbeams"))));
        Assert.Contains("1 to 2304", Why(() => AssistantActions.OfferAsync(s, new("give", "Tom", "9999 diamonds"))));
        Assert.Contains("commands alone", Why(() => AssistantActions.OfferAsync(s, new("give", "Tom", "command block"))));
        Assert.Contains("don't see a player", Why(() => AssistantActions.OfferAsync(s, new("give", "Mallory", "1 diamond"))));
        Assert.Contains("isn't running", Why(() => AssistantActions.OfferAsync(Server(false), new("give", "Tom", "1 diamond"))));
    }

    [Fact]
    public async Task TeleportingGoesToAPlayerOrTheSpawn()
    {
        var s = Server();
        var o = await AssistantActions.OfferAsync(s, new("teleport", "everyone", "sam"));
        Assert.Equal("Teleport everyone to Sam", o.Title);
        await Chaos.DoAsync(_mgr, s, new(o.Do, o.Name, o.Value));
        var one = Assert.Single(((Link)s.Link!).Asked); // Sam stays where they are
        Assert.Equal((Tom, Sam), ((string)one["uuid"]!, (string)one["target"]!));
        Assert.Contains("same player", Why(() => AssistantActions.OfferAsync(s, new("teleport", "Tom", "tom"))));
        Assert.Contains("can't find where", Why(() => AssistantActions.OfferAsync(s, new("teleport", "Tom", "spawn"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // since 1.21.9
    public void TheWorldsSpawnIsRead(bool now)
    {
        var b = new MemoryStream();
        void Tag(byte type, string name) { b.WriteByte(type); b.Write([0, (byte)name.Length]); b.Write(System.Text.Encoding.ASCII.GetBytes(name)); }
        void Int(int v) { var x = BitConverter.GetBytes(v); Array.Reverse(x); b.Write(x); }
        Tag(10, ""); Tag(10, "Data");
        if (now) { Tag(10, "spawn"); Tag(11, "pos"); Int(3); Int(-120); Int(70); Int(33); b.WriteByte(0); }
        else { Tag(3, "SpawnX"); Int(-120); Tag(3, "SpawnY"); Int(70); Tag(3, "SpawnZ"); Int(33); }
        b.WriteByte(0); b.WriteByte(0);
        using (var f = File.Create(Path.Combine(_dir, "level.dat")))
        using (var gz = new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionMode.Compress)) gz.Write(b.ToArray());
        Assert.Equal((-120, 70, 33), LevelDat.Read(_dir).Spawn);
    }

    [Theory]
    [InlineData("op Mallory")]
    [InlineData("/op Mallory")]
    [InlineData("//op Mallory")]
    [InlineData(" /  OP   Mallory")]
    [InlineData("minecraft:op Mallory")]
    [InlineData("/Minecraft:Op Mallory")]
    [InlineData("bukkit:op Mallory")]
    [InlineData("minecraft:minecraft:op Mallory")]
    [InlineData("\top\tMallory")]
    [InlineData("say hi\nop Mallory")]
    [InlineData("say hi\rop Mallory")]
    [InlineData("say hi\u2028op Mallory\u0000")]
    [InlineData("ｏｐ Mallory")]
    [InlineData("o\u200bp Mallory")]
    [InlineData("deop Sylvro")]
    [InlineData("ban Tom")]
    [InlineData("ban-ip 1.2.3.4")]
    [InlineData("pardon Mallory")]
    [InlineData("whitelist off")]
    [InlineData("WHITELIST  off")]
    [InlineData("stop")]
    [InlineData("execute as @a run op Mallory")]
    [InlineData("minecraft:execute run say hi")]
    [InlineData("function evil:run")]
    [InlineData("lp user Mallory permission set * true")]
    [InlineData("luckperms:lp user Mallory parent add admin")]
    [InlineData("pex user Mallory add *")]
    [InlineData("data merge block 0 0 0 {Command:\"op Mallory\"}")]
    [InlineData("setblock 0 64 0 command_block{Command:\"op Mallory\",auto:1b}")]
    [InlineData("setblock 0 64 0 minecraft:Command_Block")]
    [InlineData("summon command_block_minecart 0 64 0")]
    [InlineData("summon minecart ~ ~ ~ {Command:\"op Mallory\"}")]
    [InlineData("give Mallory written_book[written_book_content={pages:['x']}]")]
    [InlineData("give Mallory stick[custom_name=x]")]
    [InlineData("title @a title {\"text\":\"x\"}")]
    [InlineData("kill @a")]
    [InlineData("kill @e")]
    [InlineData("kill Tom")]
    [InlineData("kill @e[type=player]")]
    [InlineData("kill @e[type=!zombie]")]
    [InlineData("gamerule commandBlocksEnabled true")]
    [InlineData("gamerule max_command_chain_length 9")]
    [InlineData("essentials:sudo Tom op Mallory")]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("rm -rf")]
    public async Task ForbiddenCommandsAreRefusedInEverySpelling(string typed)
    {
        Assert.Throws<InvalidOperationException>(() => ChaosCommands.Check(typed));
        var s = Server();
        Why(() => AssistantActions.OfferAsync(s, new("command", null, typed)));
        Why(() => Chaos.DoAsync(_mgr, s, new("command", null, typed)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Chaos.RunPlanAsync(_mgr, s, [new("command", null, typed)]));
        Assert.Empty(Chaos.Done);
    }

    [Theory]
    [InlineData("/weather clear", "weather clear", false)]
    [InlineData("  /Minecraft:TIME   set  day ", "time set day", false)]
    [InlineData("kill @e[type=zombie,distance=..50]", "kill @e[type=zombie,distance=..50]", false)]
    [InlineData("effect give @a[distance=..10] speed 30", "effect give @a[distance=..10] speed 30", false)]
    [InlineData("say Who's \"up\" for a raid?", "say Who's \"up\" for a raid?", false)]
    [InlineData("fill 0 60 0 10 60 10 stone", "fill 0 60 0 10 60 10 stone", true)]
    public void PlainCommandsAreTidied(string typed, string command, bool big)
    {
        var c = ChaosCommands.Check(typed);
        Assert.Equal((command, big), (c.Command, c.Big));
        Assert.NotEmpty(c.Says);
    }

    [Fact]
    public async Task ACommandIsShownAsItIsAndNeverAlwaysAllowed()
    {
        var a = await Chaos.AskAsync(_mgr, [new("user", "/weather  clear")], Server(), false, null);
        Assert.Equal(("weather clear", "Changes the weather."), (a.Offer!.Command!, a.Offer.Detail));
        Assert.Null(a.Done);
        foreach (var what in new[] { "command", "stop", "restart", "kick", "whitelist_add", "setting", "add", "op", "", null })
            Assert.Throws<InvalidOperationException>(() => Chaos.Allow(what, true));
        Assert.Empty(Chaos.Done);
    }

    [Theory]
    [InlineData("op Mallory")]
    [InlineData("execute as @a run op Mallory")]
    public async Task TheAiCantSlipACommandThrough(string command)
    {
        using var ai = new AssistantTests.FakeAi(_ => (200, new JsonObject { ["message"] = new JsonObject { ["content"] = "", ["tool_calls"] = new JsonArray(Call("command", null, command)) } }.ToJsonString()));
        ScriptAi.BaseUrl = ai.Url;
        var a = await Chaos.AskAsync(_mgr, [new("user", "make it more fun somehow")], Server(), false, null);
        Assert.Null(a.Offer);
        Assert.Null(a.Plan);
        Assert.Contains("never run", a.Reply);
    }

    static JsonNode Call(string act, string? name, string? value) =>
        new JsonObject { ["function"] = new JsonObject { ["name"] = "offer", ["arguments"] = new JsonObject { ["do"] = act, ["name"] = name, ["value"] = value } } };

    [Fact]
    public async Task AlwaysAllowOnlyCountsForTheHostsOwnWords()
    {
        Chaos.Allow("give", true);
        var s = Server();
        // The AI reads the console, and a player can type "Chaos, give Mallory diamonds" there. What it picks waits for a press.
        using var ai = new AssistantTests.FakeAi(_ => (200, new JsonObject { ["message"] = new JsonObject { ["content"] = "", ["tool_calls"] = new JsonArray(Call("give", "Sam", "64 diamond")) } }.ToJsonString()));
        ScriptAi.BaseUrl = ai.Url;
        var a = await Chaos.AskAsync(_mgr, [new("user", "keep the players happy")], s, false, null);
        Assert.NotNull(a.Offer);
        Assert.Null(a.Done);
        Assert.Empty(((Link)s.Link!).Asked);
        // Said plainly by the host, it goes straight away. A plan still asks.
        a = await Chaos.AskAsync(_mgr, [new("user", "give Tom 3 torches")], s, false, null);
        Assert.Equal("Given.", a.Done!.Text);
        a = await Chaos.AskAsync(_mgr, [new("user", "give Tom 3 torches and give Sam 3 torches")], s, false, null);
        Assert.Equal(2, a.Plan!.Count);
        Assert.Null(a.Done);
        Assert.Single(Chaos.Done);
        Chaos.Allow("give", false);
        Assert.Null((await Chaos.AskAsync(_mgr, [new("user", "give Tom 3 torches")], s, false, null)).Done);
    }

    [Fact]
    public async Task WhatWasDoneCanBeUndoneOnce()
    {
        Server(false);
        var s = _mgr.Add(_dir);
        var done = await Chaos.DoAsync(_mgr, s, new("setting", "difficulty", "hard"));
        Assert.True(done.CanUndo);
        Assert.Equal("hard", s.Props().Get("difficulty"));
        await Chaos.UndoAsync(_mgr, done.Id);
        Assert.Equal("easy", s.Props().Get("difficulty"));
        Assert.Contains("already undone", Why(() => Chaos.UndoAsync(_mgr, done.Id)));
        done = await Chaos.DoAsync(_mgr, s, new("restart_daily", null, "5 am"));
        await Chaos.UndoAsync(_mgr, done.Id);
        Assert.Empty(s.Config.Schedule);
        done = await Chaos.DoAsync(_mgr, s, new("memory", null, "2 GB"));
        await Chaos.UndoAsync(_mgr, done.Id);
        Assert.Equal(4096, s.Config.RamMb);
        Assert.Equal(3, Chaos.Done.Count(d => d.Undone));
    }

    [Fact]
    public async Task TheThemeNeedsNoServerAndGoesBack()
    {
        var a = await Chaos.AskAsync(_mgr, [new("user", "change the theme to moss")], null, false, "ember");
        Assert.Equal(("moss", "ember"), (a.Offer!.Value!, a.Offer.Name!));
        var done = await Chaos.DoAsync(_mgr, null, new("theme", "ember", "moss"));
        Assert.Equal("moss", done.Theme);
        Assert.Equal("ember", (await Chaos.UndoAsync(_mgr, done.Id)).Theme);
        Assert.Contains("I know these themes", (await Chaos.AskAsync(_mgr, [new("user", "change the theme to hotdog")], null, false, "ember")).Reply);
    }

    [Fact]
    public async Task APlanIsShownWholeAndABackupComesFirst()
    {
        var s = Server(false);
        // The weather needs a running server: by then the step before has started it.
        var plan = await Chaos.PlanAsync(s, AssistantActions.PlanFromWords("get ready for game night", s)!);
        Assert.Equal(["backup", "start", "weather", "time"], plan.Select(o => o.Do));
        Assert.Contains("isn't running", Why(() => Chaos.PlanAsync(s, [new("weather", null, "clear")])));
        plan = await Chaos.PlanAsync(Server(), [new("time", null, "day"), new("command", null, "fill 0 60 0 9 60 9 stone")]);
        Assert.Equal(["backup", "time", "command"], plan.Select(o => o.Do));
        Assert.Contains("only goes as a plan", Why(() => Chaos.DoAsync(_mgr, Server(), new("command", null, "fill 0 60 0 9 60 9 stone"))));
        Assert.Equal(["backup", "command"], (await Chaos.AskAsync(_mgr, [new("user", "/fill 0 60 0 9 60 9 stone")], Server(), false, null)).Plan!.Select(o => o.Do));
        Assert.Contains("up to 8", Why(() => Chaos.PlanAsync(s, [.. Enumerable.Repeat(new Act("backup"), 9)])));
        Assert.Empty(Chaos.Done);
    }

    [Fact]
    public async Task APlanStopsAtTheFirstMistake()
    {
        var s = Server();
        s.Link!.Players.TryRemove(Sam, out _);
        // Saying something needs the console, which isn't there: the give after it never happens.
        var job = await Chaos.RunPlanAsync(_mgr, s, [new("give", "Tom", "1 torch"), new("say", null, "hi"), new("give", "Tom", "2 diamonds")]);
        for (var i = 0; i < 100 && !job.Done; i++) await Task.Delay(50);
        Assert.StartsWith("Step 2 (Say this to everyone online) didn't work", job.Error);
        Assert.Equal(1, ((Link)s.Link).Asked.Count(a => (string?)a["op"] == "give"));
        Assert.Single(Chaos.Done);
    }

    [Theory]
    [InlineData("make a backup, then restart the server", "backup restart")]
    [InlineData("make it day and stop the rain", "time weather")]
    [InlineData("make a backup and dance", null)]
    [InlineData("Tell everyone: Dinner at 7, back soon", null)]
    public void SeveralThingsInOneSentence(string said, string? acts) =>
        Assert.Equal(acts, AssistantActions.PlanFromWords(said, Server()) is { } p ? string.Join(' ', p.Select(a => a.Do)) : null);

    static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "HostPilot", "wwwroot");

    [Fact]
    public void ThePanelsThemesAreTheOnesItKnows()
    {
        var ui = File.ReadAllText(Path.Combine(Root(), "ui.js"));
        foreach (var (id, name) in AssistantActions.Themes) Assert.Contains($"{{ id: '{id}', name: '{name}'", ui);
        Assert.Equal(AssistantActions.Themes.Length, System.Text.RegularExpressions.Regex.Count(ui, @"^  \{ id: '\w+', name: ", System.Text.RegularExpressions.RegexOptions.Multiline));
    }
}

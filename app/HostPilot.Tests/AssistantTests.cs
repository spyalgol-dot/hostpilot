using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using HostPilot.Core;
using Xunit;

namespace HostPilot.Tests;

/// <summary>What the assistant may do: a plain sentence or the AI picks it, HostPilot checks and words it, and nothing runs on its own.</summary>
[Collection("Ollama")] // one stand-in for the AI at a time
public sealed class AssistantTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-assist-").FullName;
    readonly Func<long> _memory = AssistantActions.TotalMemory;
    readonly Func<string, ServerInstance, CancellationToken, Task<List<(string, string, string, string)>>> _search = AssistantActions.SearchAsync;
    readonly string _ai = ScriptAi.BaseUrl;

    public AssistantTests() => AssistantActions.TotalMemory = () => 16384;
    public void Dispose() { Directory.Delete(_dir, true); AssistantActions.TotalMemory = _memory; AssistantActions.SearchAsync = _search; ScriptAi.BaseUrl = _ai; }

    ServerInstance Server(string loader = "fabric", string props = "difficulty=easy\npvp=true\nwhite-list=false\n")
    {
        Json.Write(Path.Combine(_dir, "hostpilot.json"), new ServerConfig { Name = "Survival", McVersion = "26.3", Loader = loader, RamMb = 4096 });
        File.WriteAllText(Path.Combine(_dir, "server.properties"), props);
        return new ServerInstance(_dir, new Hub());
    }

    static string Why(Func<Task> f) => Assert.ThrowsAsync<InvalidOperationException>(f).GetAwaiter().GetResult().Message;

    [Theory]
    [InlineData("Restart the server", "restart", null, null)]
    [InlineData("please restart my server now.", "restart", null, null)]
    [InlineData("can you start survival?", "start", null, null)]
    [InlineData("Turn off the server", "stop", null, null)]
    [InlineData("make a backup", "backup", null, null)]
    [InlineData("back up the world", "backup", null, null)]
    [InlineData("back up every 6 hours", "backup_every", null, "6")]
    [InlineData("restart the server every day at 5 am", "restart_daily", null, "05:00")]
    [InlineData("Set the difficulty to Hard", "setting", "difficulty", "hard")]
    [InlineData("make it peaceful", "setting", "difficulty", "peaceful")]
    [InlineData("turn pvp off", "setting", "pvp", "off")]
    [InlineData("disable PvP", "setting", "pvp", "off")]
    [InlineData("turn on keep inventory", "setting", "keep_inventory", "on")]
    [InlineData("turn on the whitelist", "setting", "whitelist", "on")]
    [InlineData("set the view distance to 12", "setting", "view_distance", "12")]
    [InlineData("allow 30 players", "setting", "max_players", "30")]
    [InlineData("give it 6 GB of ram", "memory", null, "6 gb")]
    [InlineData("make it day", "time", null, "day")]
    [InlineData("stop the rain", "weather", null, "clear")]
    [InlineData("Tell everyone: Dinner at 7, back soon", "say", null, "Dinner at 7, back soon")]
    [InlineData("kick Sam_99", "kick", "Sam_99", null)]
    [InlineData("add Kim to the whitelist", "whitelist_add", "Kim", null)]
    [InlineData("whitelist Kim", "whitelist_add", "Kim", null)]
    [InlineData("install the Simple Voice Chat mod", "add", "Simple Voice Chat", null)]
    [InlineData("update all my mods", "update_addons", null, null)]
    public void PlainSentencesNeedNoAi(string said, string act, string? name, string? value) =>
        Assert.Equal(new AssistantActions.Act(act, name, value), AssistantActions.FromWords(said, "Survival"));

    [Theory]
    [InlineData("How do I restart the server?")]
    [InlineData("Why won't my friends connect?")]
    [InlineData("the server stops when I start it")]
    [InlineData("op Mallory")]
    [InlineData("turn off online mode")]
    [InlineData("delete the server")]
    [InlineData("add more players")]
    [InlineData("stop")]
    [InlineData("update")]
    public void AnythingElseIsLeftToTheAi(string said) => Assert.True(AssistantActions.FromWords(said, "Survival") is null or { Do: "stop" });

    [Theory]
    [InlineData("How do I back up?", false)]
    [InlineData("please, why is it slow", false)]
    [InlineData("can you make the game harder", true)]
    [InlineData("I want PvP off", true)]
    public void OnlyAsksToDoSomethingGetTheList(string said, bool may) => Assert.Equal(may, AssistantActions.MayOffer(said));

    [Fact]
    public async Task ASettingIsWordedThenSavedOnlyWhenRun()
    {
        var s = Server();
        var o = await AssistantActions.OfferAsync(s, new("setting", "Difficulty", "HARD"));
        Assert.Equal(("Difficulty: hard", "Counts from the next start. It's easy now.", "hard"), (o.Title, o.Detail, o.Value!));
        Assert.Equal("easy", s.Props().Get("difficulty"));
        Assert.Equal("Saved.", (await AssistantActions.RunAsync(null!, s, new(o.Do, o.Name, o.Value))).Text);
        Assert.Equal("hard", s.Props().Get("difficulty"));
        Assert.Contains("already hard", Why(() => AssistantActions.OfferAsync(s, new("setting", "difficulty", "hard"))));
    }

    [Fact]
    public async Task WhatCantBeDoneSaysWhy()
    {
        var s = Server();
        Assert.Contains("isn't running", Why(() => AssistantActions.OfferAsync(s, new("say", null, "hi"))));
        Assert.Contains("game rule", Why(() => AssistantActions.OfferAsync(s, new("setting", "keep_inventory", "on"))));
        Assert.Contains("can be peaceful", Why(() => AssistantActions.OfferAsync(s, new("setting", "difficulty", "nightmare"))));
        Assert.Contains("already off", Why(() => AssistantActions.OfferAsync(s, new("stop"))));
        foreach (var bad in new[] { "online-mode", "rcon.password", "server-port", "enforce-secure-profile", "" })
            Assert.Contains("can't change that setting", Why(() => AssistantActions.OfferAsync(s, new("setting", bad, "off"))));
        Assert.Contains("isn't something", Why(() => AssistantActions.OfferAsync(s, new("op", "Mallory"))));
        Assert.Contains("isn't something", Why(() => AssistantActions.RunAsync(null!, s, new("add", "../evil"))));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task MemoryStaysWithinThePc()
    {
        var s = Server();
        Assert.Contains("14 GB at most", Why(() => AssistantActions.OfferAsync(s, new("memory", null, "15 GB"))));
        Assert.Contains("at least 1 GB", Why(() => AssistantActions.OfferAsync(s, new("memory", null, "512 mb"))));
        await AssistantActions.RunAsync(null!, s, new("memory", null, "6"));
        Assert.Equal(6144, s.Config.RamMb);
        // What the button sends back is megabytes already.
        await AssistantActions.RunAsync(null!, s, new("memory", null, "8192"));
        Assert.Equal(8192, s.Config.RamMb);
    }

    [Fact]
    public async Task ADailyRestartIsAddedOnce()
    {
        var s = Server();
        await AssistantActions.RunAsync(null!, s, new("restart_daily", null, "5 am"));
        Assert.Equal("05:00", Assert.Single(s.Config.Schedule).Time);
        Assert.Contains("already", Why(() => AssistantActions.OfferAsync(s, new("restart_daily", null, "05:00"))));
        Assert.Null(AssistantActions.Clock("25:00"));
        Assert.Equal("17:30", AssistantActions.Clock("5:30 PM"));
    }

    [Fact]
    public async Task AddingAModNamesTheOneItWillAdd()
    {
        AssistantActions.SearchAsync = (_, _, _) => Task.FromResult(new List<(string, string, string, string)>
            { ("AAAAAAAA", "voice-extras", "Voice Extras", "Not this"), ("9eGKb6K1", "simple-voice-chat", "Simple Voice Chat", "Talk to people near you.") });
        var s = Server();
        var o = await AssistantActions.OfferAsync(s, new("add", "simple voice chat"));
        Assert.Equal(("Add Simple Voice Chat", "9eGKb6K1"), (o.Title, o.Name!));
        Assert.Contains("couldn't find", Why(() => AssistantActions.OfferAsync(s, new("add", "warp drive"))));
        Assert.Contains("takes no mods", Why(() => AssistantActions.OfferAsync(Server("vanilla"), new("add", "simple voice chat"))));
    }

    [Theory]
    [InlineData("""{"tool_calls":[{"function":{"name":"offer","arguments":{"do":"setting","name":"difficulty","value":"hard"}}}]}""", "setting", "hard")]
    [InlineData("""{"tool_calls":[{"function":{"name":"offer","arguments":"{\"do\":\"memory\",\"value\":6}"}}]}""", "memory", "6")]
    [InlineData("""{"tool_calls":[{"function":{"name":"restart","arguments":{}}}]}""", "restart", null)]
    [InlineData("""{"tool_calls":[{"function":{"name":"offer","arguments":{"do":"format_disk"}}}]}""", null, null)]
    [InlineData("""{"content":"hello"}""", null, null)]
    [InlineData("""{"tool_calls":"nonsense"}""", null, null)]
    public void TheAiCanOnlyPickFromTheList(string message, string? act, string? value)
    {
        var got = AssistantActions.FromAi(JsonNode.Parse(message));
        Assert.Equal((act, value), (got?.Do, got?.Value));
    }

    [Fact]
    public async Task APlainSentenceGetsAnOfferWithNoAiOnThePc()
    {
        ScriptAi.BaseUrl = "http://127.0.0.1:1";
        var s = Server();
        var a = await Assistant.AskAsync([new("user", "Turn off PvP")], s, false);
        Assert.Equal(("setting", "pvp", "false"), (a.Offer!.Do, a.Offer.Name!, a.Offer.Value!));
        a = await Assistant.AskAsync([new("user", "stop the server")], s, false);
        Assert.Null(a.Offer);
        Assert.Contains("already off", a.Reply);
        Assert.Equal("true", s.Props().Get("pvp"));
    }

    [Fact]
    public async Task AModelWithoutActionsStillAnswers()
    {
        using var ai = new FakeAi(body => body.Contains("\"tools\"") ? (400, """{"error":"this model does not support tools"}""") : (200, """{"message":{"content":"Use a lower view distance."}}"""));
        ScriptAi.BaseUrl = ai.Url;
        var a = await Assistant.AskAsync([new("user", "make it less laggy somehow")], Server(), false);
        Assert.Equal(("Use a lower view distance.", null), (a.Reply, a.Offer));
        Assert.Equal(2, ai.Asked);
    }

    [Fact]
    public async Task TheAisPickIsCheckedAndWordedHere()
    {
        using var ai = new FakeAi(_ => (200, """{"message":{"content":"","tool_calls":[{"function":{"name":"offer","arguments":{"do":"setting","name":"difficulty","value":"hard"}}}]}}"""));
        ScriptAi.BaseUrl = ai.Url;
        var s = Server();
        var a = await Assistant.AskAsync([new("user", "I want tougher monsters")], s, false);
        Assert.Equal("Difficulty: hard", a.Offer!.Title);
        Assert.Equal("easy", s.Props().Get("difficulty"));
    }

    /// <summary>Ollama's three answers HostPilot looks at.</summary>
    internal sealed class FakeAi : IDisposable
    {
        readonly HttpListener _l;
        public string Url { get; }
        public int Asked;

        public FakeAi(Func<string, (int, string)> chat)
        {
            // Another program may already have the port that comes up, so it tries a few.
            for (var tries = 0; ; tries++)
            {
                Url = $"http://127.0.0.1:{21000 + Random.Shared.Next(9000)}";
                _l = new HttpListener();
                _l.Prefixes.Add(Url + "/");
                try { _l.Start(); break; }
                catch (HttpListenerException) when (tries < 20) { }
            }
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _l.GetContextAsync(); } catch (Exception) { return; }
                    var (code, text) = c.Request.Url!.AbsolutePath switch
                    {
                        "/api/version" => (200, """{"version":"1"}"""),
                        "/api/chat" => Chat(await new StreamReader(c.Request.InputStream).ReadToEndAsync()),
                        _ => (200, """{"models":[{"name":"qwen2.5:1.5b","size":1}]}"""),
                    };
                    c.Response.StatusCode = code;
                    c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(text));
                    c.Response.Close();
                }
            });
            (int, string) Chat(string body) { Interlocked.Increment(ref Asked); return chat(body); }
        }

        public void Dispose() => _l.Close();
    }
}

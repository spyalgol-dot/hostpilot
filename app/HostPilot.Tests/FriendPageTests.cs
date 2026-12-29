using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>The page of a friend who only plays: what it shows, and what it never does.</summary>
[Collection("Panels")]
public sealed class FriendPageTests : IDisposable
{
    const string Mia = "0f2c1f3a-9a3b-4c55-8d0e-1b2a3c4d5e6f", Rob = "7a1b2c3d-4e5f-4061-8273-8495a6b7c8d9";
    readonly string _root = Directory.CreateTempSubdirectory("hp-friend-").FullName;
    readonly ServerManager _mgr = new(new Hub());
    readonly ServerInstance _one, _two;
    readonly People _people;
    readonly PhonePanel _panel;

    public FriendPageTests()
    {
        PhonePanel.AllowThisPc = true;
        FriendPage.Forget();
        File.WriteAllText(Path.Combine(_root, "phone.html"), "the phone page");
        File.WriteAllText(Path.Combine(_root, "people.json"), $$"""{"port":{{Net.FreePort(41500)}}}""");
        (_one, _two) = (Server("Survival"), Server("Hidden"));
        _people = new People(Path.Combine(_root, "people.json"));
        _panel = new PhonePanel(_mgr, _people, _root);
    }

    public void Dispose()
    {
        _panel.DisposeAsync().AsTask().GetAwaiter().GetResult();
        PhonePanel.AllowThisPc = false;
        Directory.Delete(_root, true);
    }

    ServerInstance Server(string name)
    {
        var dir = Path.Combine(_root, name);
        void Put(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, file))!);
            File.WriteAllText(Path.Combine(dir, file), text);
        }
        Put("usercache.json", $$"""[{"name":"Mia_","uuid":"{{Mia}}"},{"name":"Rob","uuid":"{{Rob}}"}]""");
        foreach (var (uuid, ticks, deaths) in new[] { (Mia, 72_000 * 41, 9), (Rob, 72_000 * 50, 2) })
            Put($"world/stats/{uuid}.json", $$$$"""{"stats":{"minecraft:custom":{"minecraft:play_time":{{{{ticks}}}},"minecraft:deaths":{{{{deaths}}}}}}}""");
        Put($"world/advancements/{Mia}.json", """{"minecraft:story/root":{"done":true},"minecraft:end/kill_dragon":{"done":false},"minecraft:recipes/misc/map":{"done":true},"DataVersion":1}""");
        new ServerConfig { Name = name, McVersion = "1.21.4", InviteKeys = new() { ["tailscale"] = "https://login.tailscale.com/admin/invite/SECRET1" } }.Save(dir);
        var s = _mgr.Add(dir);
        var t = DateTime.UtcNow.AddDays(-2);
        s.Story.Add(new(t, StoryNotes.Join, "Mia_"));
        s.Story.Add(new(t.AddHours(1), StoryNotes.Leave, "Mia_"));
        return s;
    }

    async Task<HttpClient> SignInAsync(string role, string? player)
    {
        var code = _people.Add("Mia", role, [_one.Id], player);
        await _panel.ApplyAsync();
        var c = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(_panel.Addresses.Single(a => a.Url.Contains("127.0.0.1")).Url) };
        c.DefaultRequestHeaders.Add("X-HostPilot", "1");
        Assert.True((await c.PostAsJsonAsync("api/in", new { code })).IsSuccessStatusCode);
        return c;
    }

    [Fact]
    public async Task AFriendSeesThePageAndNothingElse()
    {
        using var c = await SignInAsync(People.Friend, "mia_");
        _one.AppendLog(["[12:00:00] [Server thread/INFO]: Rob[/10.1.2.3:5555] logged in with entity id 5 at ([world]12.5, 64.0, -80.5)", "[12:00:01] [Server thread/INFO]: <Rob> the secret base"]);
        var state = await c.GetStringAsync("api/state");
        var more = await c.GetStringAsync($"api/friend/{_one.Id}");
        foreach (var no in new[] { Environment.MachineName, "Hidden", _root, "secret base", "10.1.2.3", "SECRET1", "\"chat\"", "\"log\"", "ramMb", Mia })
        {
            Assert.DoesNotContain(no, state);
            Assert.DoesNotContain(no, more);
        }
        var page = JsonNode.Parse(more)!;
        Assert.Equal((41 * 60, 1, 9), ((int)page["you"]!["minutes"]!, (int)page["you"]!["goals"]!, (int)page["you"]!["deaths"]!));
        Assert.Single(page["chapters"]!.AsArray());
        Assert.Equal("Mia_", (string)page["last"]!["players"]![0]!["name"]!);
        Assert.True((await c.GetAsync($"api/friend/{_one.Id}/chapters/{(string)page["last"]!["day"]!}")).IsSuccessStatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync($"api/servers/{_one.Id}")).StatusCode);
        foreach (var act in new[] { "start", "stop", "say", "command", "backup" })
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync($"api/servers/{_one.Id}/{act}", new { text = "x" })).StatusCode);
        Assert.False((await c.GetAsync($"api/friend/{_two.Id}")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task ComingToTheGameNightIsOneTap()
    {
        using var c = await SignInAsync(People.Friend, null);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("api/night", new { coming = true })).StatusCode); // nothing planned
        try
        {
            _mgr.Night.Make(_one.Id, DateTime.Now.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm"), false, DateTime.Now);
            Assert.True((await c.PostAsJsonAsync("api/night", new { coming = true })).IsSuccessStatusCode);
            Assert.True((bool)JsonNode.Parse(await c.GetStringAsync("api/state"))!["night"]!["mine"]!);
            _mgr.Night.Make(_two.Id, DateTime.Now.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm"), false, DateTime.Now);
            Assert.Null(JsonNode.Parse(await c.GetStringAsync("api/state"))!["night"]); // on a server they don't see
        }
        finally { _mgr.Night.Cancel(); }
    }

    [Fact]
    public void JoiningNeverGivesAwayAKeyOrAPassword()
    {
        foreach (var way in new[] { Connections.Tailscale, Connections.ZeroTier, Connections.Radmin })
        {
            var steps = FriendPage.Safe(new Invite.Facts("Raft", "minecraft", "Minecraft", way, "100.64.0.1") { Mc = "1.21.4", Key = "KEY12345", Password = "hunter2", Map = "http://192.168.1.5:8123", HomeAddress = "192.168.1.5" });
            var text = System.Text.Json.JsonSerializer.Serialize(steps);
            Assert.Contains("100.64.0.1", text);
            foreach (var no in new[] { "KEY12345", "hunter2", "192.168.1.5" }) Assert.DoesNotContain(no, text);
        }
    }

    [Fact]
    public void AnInGameNameIsCheckedAndKept()
    {
        Assert.Throws<InvalidOperationException>(() => _people.Add("Tom", People.Friend, null, "a b; op"));
        _people.Add("Tom", People.Friend, null, " Tom_1 ");
        Assert.Contains("\"Tom_1\"", System.Text.Json.JsonSerializer.Serialize(new People(Path.Combine(_root, "people.json")).View()));
    }
}

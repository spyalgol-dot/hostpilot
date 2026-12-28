using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>The panel for phones and helpers: who gets in, and what each role can't do.</summary>
[Collection("Panels")]
public sealed class PhonePanelTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-phone-").FullName;
    readonly ServerManager _mgr = new(new Hub());
    readonly ServerInstance _one, _two;
    readonly People _people;
    readonly PhonePanel _panel;
    string _url = "";

    public PhonePanelTests()
    {
        PhonePanel.AllowThisPc = true;
        File.WriteAllText(Path.Combine(_root, "phone.html"), "the phone page");
        File.WriteAllText(Path.Combine(_root, "secret.txt"), "no");
        // From a number no other test looks from: Windows lets two programs share one, and visitors end up at the wrong door.
        File.WriteAllText(Path.Combine(_root, "people.json"), $$"""{"port":{{Net.FreePort(44000)}}}""");
        (_one, _two) = (Server("one"), Server("two"));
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
        var dir = Directory.CreateDirectory(Path.Combine(_root, name + Guid.NewGuid().ToString("n")[..6])).FullName;
        new ServerConfig { Name = name, McVersion = "1.21.4" }.Save(dir);
        return _mgr.Add(dir);
    }

    async Task<string> AddAsync(string role, params ServerInstance[] only)
    {
        var code = _people.Add("Ben", role, only.Length == 0 ? null : only.Select(s => s.Id).ToList());
        await _panel.ApplyAsync();
        _url = _panel.Addresses.Single(a => a.Url.Contains("127.0.0.1")).Url;
        return code;
    }

    HttpClient Phone()
    {
        var c = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(_url) };
        c.DefaultRequestHeaders.Add("X-HostPilot", "1");
        return c;
    }

    static Task<HttpResponseMessage> In(HttpClient c, string code) => c.PostAsJsonAsync("api/in", new { code });

    [Fact]
    public async Task NothingListensUntilSomeoneIsAdded()
    {
        await _panel.ApplyAsync();
        Assert.Empty(_panel.Addresses);
        await AddAsync(People.Watch);
        using var c = Phone();
        Assert.Equal("the phone page", await c.GetStringAsync(""));
        _people.Remove(Id());
        await _panel.ApplyAsync();
        Assert.Empty(_panel.Addresses);
        await Assert.ThrowsAsync<HttpRequestException>(() => c.GetStringAsync(""));
    }

    string Id() => (string)JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(_people.View(), Json.Opts))!["people"]![0]!["id"]!;

    [Fact]
    public async Task ALinkWorksOnceAndSignsOneDeviceIn()
    {
        var code = await AddAsync(People.Watch);
        using var phone = Phone();
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("api/state")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await In(phone, code[..^1] + "x")).StatusCode);
        var ok = await In(phone, code);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var cookie = ok.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Equal("Ben", (string?)(await phone.GetFromJsonAsync<JsonNode>("api/state"))!["me"]!["name"]);

        using var other = Phone();
        Assert.Equal(HttpStatusCode.Unauthorized, (await In(other, code)).StatusCode); // used
        var saved = File.ReadAllText(Path.Combine(_root, "people.json"));
        Assert.DoesNotContain(code[9..], saved);
        Assert.DoesNotContain(cookie.Split('=')[1].Split(';')[0][9..], saved.ToLowerInvariant());

        _people.SignOut(Id());
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("api/state")).StatusCode); // at once
    }

    [Fact]
    public async Task EachRoleStopsWhereItShould()
    {
        using var phone = await SignedInAsync(People.Watch);
        string[] helper = ["start", "stop", "restart", "backup", "say", "kick", "allow"], manager = ["ban", "unban", "command"];
        foreach (var what in helper.Concat(manager)) Assert.Equal(HttpStatusCode.Forbidden, await DoAsync(phone, _one, what));
        Assert.Null((await phone.GetFromJsonAsync<JsonNode>($"api/servers/{_one.Id}"))!["log"]); // the console shows addresses

        _people.Update(Id(), "Ben", People.Helper, null); // counts from the next request
        foreach (var what in manager) Assert.Equal(HttpStatusCode.Forbidden, await DoAsync(phone, _one, what));
        foreach (var what in new[] { "say", "kick", "allow" }) Assert.Equal(HttpStatusCode.BadRequest, await DoAsync(phone, _one, what)); // allowed, but the server is off

        _people.Update(Id(), "Ben", People.Manager, null);
        foreach (var what in manager) Assert.Equal(HttpStatusCode.BadRequest, await DoAsync(phone, _one, what));
        Assert.NotNull((await phone.GetFromJsonAsync<JsonNode>($"api/servers/{_one.Id}"))!["log"]);
    }

    async Task<HttpClient> SignedInAsync(string role, params ServerInstance[] only)
    {
        var code = await AddAsync(role, only);
        var phone = Phone();
        (await In(phone, code)).EnsureSuccessStatusCode();
        return phone;
    }

    static async Task<HttpStatusCode> DoAsync(HttpClient c, ServerInstance s, string what, string text = "Steve") =>
        (await c.PostAsJsonAsync($"api/servers/{s.Id}/{what}", new { text })).StatusCode;

    [Fact]
    public async Task AHelperOnlyKnowsTheServersPickedForThem()
    {
        using var phone = await SignedInAsync(People.Manager, _one);
        var seen = (await phone.GetFromJsonAsync<JsonNode>("api/state"))!["servers"]!.AsArray();
        Assert.Equal(_one.Id, (string?)Assert.Single(seen)!["id"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await phone.GetAsync($"api/servers/{_two.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, await DoAsync(phone, _two, "stop"));
        Assert.DoesNotContain("two", await phone.GetStringAsync("api/state"));
    }

    [Fact]
    public async Task OtherSitesAndOtherPathsGetNothing()
    {
        using var phone = await SignedInAsync(People.Manager);
        foreach (var path in new[] { "secret.txt", "people.json", "api/people", "api/servers/x/files", $"api/servers/{_one.Id}/config", $"api/servers/{_one.Id}/scripts", "api/setup", "ws" })
            Assert.Equal(HttpStatusCode.NotFound, (await phone.GetAsync(path)).StatusCode);

        async Task<HttpStatusCode> Sent(Action<HttpRequestMessage> change, bool header = true)
        {
            using var c = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(_url) };
            using var m = new HttpRequestMessage(HttpMethod.Post, "api/in") { Content = JsonContent.Create(new { code = "" }) };
            if (header) m.Headers.Add("X-HostPilot", "1");
            change(m);
            return (await c.SendAsync(m)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await Sent(_ => { }));
        Assert.Equal(HttpStatusCode.Forbidden, await Sent(_ => { }, header: false));
        Assert.Equal(HttpStatusCode.Forbidden, await Sent(m => m.Headers.Host = "evil.example"));
        Assert.Equal(HttpStatusCode.Forbidden, await Sent(m => m.Headers.Add("Origin", "http://evil.example")));
    }

    [Fact]
    public async Task WhatTheyTypeCantBecomeASecondCommand()
    {
        using var phone = await SignedInAsync(People.Helper);
        foreach (var bad in new[] { "@a", "Steve\nop Ben", "Steve reason", "", "../x" })
        {
            var r = await phone.PostAsJsonAsync($"api/servers/{_one.Id}/kick", new { text = bad });
            Assert.Contains("isn't a player name", await r.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task TheHostSeesWhoDidWhat()
    {
        using var phone = await SignedInAsync(People.Helper);
        Assert.Equal(HttpStatusCode.OK, await DoAsync(phone, _one, "stop"));
        var acts = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(_people.View(), Json.Opts))!["acts"]!.AsArray();
        Assert.Equal("stopped the server", (string?)Assert.Single(acts)!["what"]);
        Assert.Contains(_one.Log(), l => l.Contains("Ben stopped the server"));
    }

    [Fact]
    public void AnOldLinkAndAnInventedRoleAreRefused()
    {
        var file = Path.Combine(_root, "p2.json");
        var code = new People(file).Add("Cy", People.Helper, null);
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["list"]![0]!["linkUntil"] = DateTime.UtcNow.AddMinutes(-1);
        json["list"]![0]!["role"] = "owner";
        File.WriteAllText(file, json.ToJsonString());
        var again = new People(file);
        Assert.Null(again.SignIn(code, "PC", ""));
        Assert.Contains("\"role\": \"watch\"", System.Text.Json.JsonSerializer.Serialize(again.View(), Json.Opts));
        Assert.Throws<InvalidOperationException>(() => again.Add("Di", "owner", null));
        Assert.Throws<InvalidOperationException>(() => again.Add(" ", People.Watch, null));
        Assert.Throws<InvalidOperationException>(() => again.Add("Di", People.Watch, []));
    }
}

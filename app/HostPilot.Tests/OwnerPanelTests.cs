using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;

namespace HostPilot.Tests;

/// <summary>The owner's other computers: the whole panel, and nobody in it without a key.</summary>
[Collection("Panels")] // both listen on this PC's own address, which is a switch the two share
public sealed class OwnerPanelTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-owner-").FullName;
    readonly ServerManager _mgr = new(new Hub());
    readonly int _port = Net.FreePort(42000);

    public OwnerPanelTests()
    {
        File.WriteAllText(Path.Combine(_root, "index.html"), "the panel");
        File.WriteAllText(Path.Combine(_root, "owner.html"), "the door");
        File.WriteAllText(Path.Combine(_root, "app.js"), "code");
    }

    public void Dispose() => Directory.Delete(_root, true);

    async Task<WebApplication> RunAsync(Owners owners, bool away)
    {
        var app = WebHost.Build(_mgr, _port, _root, owners, away ? [IPAddress.Loopback] : null);
        await app.StartAsync();
        return app;
    }

    HttpClient Pc(bool redirect = false)
    {
        var c = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = redirect }) { BaseAddress = new Uri($"http://127.0.0.1:{_port}/") };
        c.DefaultRequestHeaders.Add("X-HostPilot", "1");
        return c;
    }

    static Task<HttpResponseMessage> In(HttpClient c, string code) => c.PostAsJsonAsync("owner/in", new { code });

    static string Shown(Owners o) => System.Text.Json.JsonSerializer.Serialize(o.View(null), Json.Opts);
    static string DeviceId(Owners o) => (string)JsonNode.Parse(Shown(o))!["devices"]![0]!["id"]!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheDoorIsOpen(bool away)
    {
        var owners = new Owners(_root);
        await using var app = await RunAsync(owners, away);
        using var c = Pc();
        Assert.Equal("the door", await c.GetStringAsync("owner.html"));
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("")).StatusCode);
        foreach (var path in new[] { "app.js", "api/state", "api/system", "api/settings", "ws", "Owner.html/../app.js", "tex/1.21/x.png", "%2e/app.js", $"http://127.0.0.1:{_port}//app.js" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("api/servers", new { })).StatusCode);
        // Servers on the same machine reach HostPilot with keys of their own; from another computer that's no way in.
        Assert.Equal(away ? HttpStatusCode.Unauthorized : HttpStatusCode.NotFound, (await c.GetAsync("link/nobody")).StatusCode);
    }

    [Fact]
    public async Task ALinkLetsOneComputerInOnce()
    {
        var owners = new Owners(_root);
        await using var app = await RunAsync(owners, true);
        using var mine = Pc();
        using var other = Pc();
        Assert.Equal(HttpStatusCode.Unauthorized, (await In(mine, "0123456789abcdef")).StatusCode);
        var first = Owners.NewLink(folder: _root);
        var code = Owners.NewLink(folder: _root); // made on the command line, by another process: the older one stops working
        Assert.Equal(HttpStatusCode.Unauthorized, (await In(mine, first)).StatusCode);
        var ok = await In(mine, code);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var cookie = ok.Headers.GetValues("Set-Cookie").First().ToLowerInvariant();
        Assert.True(cookie.Contains("httponly") && cookie.Contains("samesite=strict"));
        Assert.Equal("the panel", await mine.GetStringAsync(""));
        Assert.Equal(HttpStatusCode.OK, (await mine.GetAsync("api/system")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await In(other, code)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("api/system")).StatusCode);

        // Neither the code nor the key is in any file, and a restart keeps the computer signed in.
        var key = cookie.Split('=', ';')[1];
        foreach (var f in Directory.GetFiles(_root, "*.json")) { var text = File.ReadAllText(f).ToLowerInvariant(); Assert.False(text.Contains(key) || text.Contains(code)); }
        Assert.True(new Owners(_root).Knows(key, "100.64.0.1"));

        owners.SignOut(DeviceId(owners));
        Assert.Equal(HttpStatusCode.Unauthorized, (await mine.GetAsync("api/system")).StatusCode);
    }

    [Fact]
    public async Task TheSameGuardsAsThePanelOnThisPc()
    {
        var owners = new Owners(_root);
        await using var app = await RunAsync(owners, true);
        using var c = Pc();
        Assert.Equal(HttpStatusCode.OK, (await In(c, Owners.NewLink(folder: _root))).StatusCode);
        async Task<HttpStatusCode> With(string name, string value, HttpMethod? how = null)
        {
            using var r = new HttpRequestMessage(how ?? HttpMethod.Get, "api/system");
            r.Headers.TryAddWithoutValidation(name, value);
            return (await c.SendAsync(r)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await With("Host", $"evil.example:{_port}"));
        Assert.Equal(HttpStatusCode.Forbidden, await With("Origin", "http://evil.example"));
        c.DefaultRequestHeaders.Remove("X-HostPilot");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("api/servers", new { })).StatusCode);
    }

    [Fact]
    public async Task SigningOutEndsAnOpenPanel()
    {
        var owners = new Owners(_root);
        await using var app = await RunAsync(owners, true);
        using var c = Pc();
        var key = (await In(c, Owners.NewLink(folder: _root))).Headers.GetValues("Set-Cookie").First().Split(';')[0];
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Cookie", key);
        ws.Options.Proxy = null;
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/ws"), CancellationToken.None);
        var buffer = new byte[64 * 1024];
        Assert.True((await ws.ReceiveAsync(buffer, CancellationToken.None)).Count > 0);
        owners.SignOut(DeviceId(owners));
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { while ((await ws.ReceiveAsync(buffer, soon.Token)).MessageType != WebSocketMessageType.Close) { } }
        catch (WebSocketException) { }
        Assert.False(soon.IsCancellationRequested);
    }

    [Fact]
    public async Task ListensOnlyWhileThereIsSomeoneToLetIn()
    {
        PhonePanel.AllowThisPc = true;
        try
        {
            var owners = new Owners(_root);
            var people = new People(Path.Combine(_root, "people.json"));
            await using var phones = new PhonePanel(_mgr, people, _root);
            await using var panel = new OwnerPanel(_mgr, owners, phones, _root, _port);
            panel.Start();
            await panel.ApplyAsync();
            Assert.Empty(panel.Addresses);
            // As the command line does it, with nobody telling the running HostPilot.
            var code = Owners.NewLink(folder: _root);
            for (var i = 0; i < 100 && panel.Addresses.Count == 0; i++) await Task.Delay(100);
            using var c = Pc();
            Assert.Equal(HttpStatusCode.OK, (await In(c, code)).StatusCode);
            var about = (await c.GetFromJsonAsync<JsonNode>("api/owner"))!;
            Assert.True((bool)about["list"]!["devices"]![0]!["this"]!);
            // Another link, made from there, and the helpers' page too.
            Assert.Equal(40, ((string)(await (await c.PostAsync("api/owner/link", null)).Content.ReadFromJsonAsync<JsonNode>())!["code"]!).Length);
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("api/people")).StatusCode);
            File.Delete(Path.Combine(_root, "owner-link.json"));
            Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync("api/owner/" + DeviceId(owners))).StatusCode);
            for (var i = 0; i < 100 && panel.Addresses.Count > 0; i++) await Task.Delay(100);
            await Assert.ThrowsAsync<HttpRequestException>(() => c.GetAsync("owner.html"));
        }
        finally { PhonePanel.AllowThisPc = false; }
    }

    [Fact]
    public void AnOldLinkIsNoLink()
    {
        var owners = new Owners(_root);
        Assert.False(owners.Any);
        var code = Owners.NewLink(home: true, _root);
        Assert.True(owners.Any && owners.Home);
        var file = Path.Combine(_root, "owner-link.json");
        var saved = JsonNode.Parse(File.ReadAllText(file))!;
        saved["until"] = DateTime.UtcNow.AddMinutes(-1);
        File.WriteAllText(file, saved.ToJsonString());
        Assert.False(owners.Any || owners.Home);
        Assert.Null(owners.SignIn(code, "Windows PC", "100.64.0.1"));
        // Used, one made for the home network keeps saying yes to it, until the owner says no.
        Assert.NotNull(owners.SignIn(Owners.NewLink(home: true, _root), "Windows PC", "192.168.1.4"));
        Assert.True(owners.Home);
        owners.AllowHome(false);
        Assert.False(owners.Home);
        for (var i = 0; i < 12; i++) owners.SignIn(Owners.NewLink(folder: _root), $"PC {i}", "100.64.0.1");
        Assert.Equal(10, JsonNode.Parse(Shown(owners))!["devices"]!.AsArray().Count);
    }

    [Fact]
    public void NeverListensToOthersWithoutASignIn() =>
        Assert.Throws<ArgumentException>(() => WebHost.Build(_mgr, _port, _root, null, [IPAddress.Loopback]));
}

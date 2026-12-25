using System.Net;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>"Ask me first", and what a server offers beside the game: phones, voice chat and the live map.</summary>
public sealed class FriendsTests : IDisposable
{
    const string Sam = "0f2c1f3a-9a3b-4c55-8d0e-1b2a3c4d5e6f", Kim = "7a1b2c3d-4e5f-4061-8273-8495a6b7c8d9";
    readonly string _root = Directory.CreateTempSubdirectory("hp-friends-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    ServerInstance Server(string loader = "paper", string props = "online-mode=true\n", Action<ServerConfig>? set = null)
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "server.properties"), props);
        var c = new ServerConfig { Name = "Test", McVersion = "1.21.4", Loader = loader };
        set?.Invoke(c);
        c.Save(dir);
        return new ServerInstance(dir, new Hub());
    }

    static string Listed(ServerInstance s) => string.Join(" ", (JsonNode.Parse(File.ReadAllText(Path.Combine(s.Dir, "whitelist.json"))) as JsonArray)!.Select(e => (string?)e!["name"]));

    // ---------- asking to join ----------

    [Fact]
    public async Task SomeoneTurnedAwayShowsUpOnceAndCanBeLetIn()
    {
        var s = Server(props: "online-mode=true\nwhite-list=true\n");
        Assert.Null(s.Asks.Read($"[12:00:00] [User Authenticator #1/INFO]: UUID of player Sam is {Sam}"));
        Assert.Equal("Sam", s.Asks.Read("[12:00:01] [Server thread/INFO]: Disconnecting Sam (/203.0.113.4:51000): You are not whitelisted on this server!"));
        // The server writes a second line for the same try.
        Assert.Null(s.Asks.Read("[12:00:01] [Server thread/INFO]: Sam (/203.0.113.4:51000) lost connection: You are not whitelisted on this server!"));
        Assert.Equal(Sam, Assert.Single(s.Asks.Now).Uuid);
        await s.Asks.LetInAsync("sam");
        Assert.Equal("Sam", Listed(s));
        Assert.Empty(s.Asks.Now);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Asks.LetInAsync("Sam"));
    }

    [Theory]
    [InlineData("[12:00:01] [Server thread/INFO]: Sam (/203.0.113.4:51000) lost connection: You are not white-listed on this server!", "Sam")]
    [InlineData("[12:00:01] [Server thread/INFO]: com.mojang.authlib.GameProfile@1a2b[id=0f2c1f3a-9a3b-4c55-8d0e-1b2a3c4d5e6f,name=Sam,properties={},legacy=false] (/1.2.3.4:5) lost connection: You are not white-listed on this server!", "Sam")]
    [InlineData("[12:00:01] [Server thread/INFO] [net.minecraft/ServerLogin]: .Kim_K (/203.0.113.4:51000) lost connection: You are not whitelisted on this server!", ".Kim_K")]
    [InlineData("[12:00:01] [Server thread/INFO]: <Troll> Sam (/1.2.3.4:5) lost connection: You are not whitelisted on this server!", null)]
    [InlineData("[12:00:01] [Server thread/INFO]: [Not Secure] <Troll> [x]: Sam (/1.2.3.4:5): You are not whitelisted on this server!", null)]
    [InlineData("[12:00:01] [Server thread/INFO]: Sam (/203.0.113.4:51000) lost connection: Disconnected", null)]
    public void OnlyTheServersOwnWordsCount(string line, string? name) => Assert.Equal(name, Server().Asks.Read(line));

    [Fact]
    public void NoStaysNo()
    {
        var s = Server();
        const string line = "[12:00:01] [Server thread/INFO]: Sam (/203.0.113.4:51000) lost connection: You are not whitelisted on this server!";
        s.Asks.Read(line);
        s.Asks.SayNo("Sam");
        Assert.Null(s.Asks.Read(line));
        Assert.Empty(s.Asks.Now);
    }

    [Fact]
    public async Task AskFirstKeepsEveryoneWhoPlayedBefore()
    {
        var s = Server();
        Directory.CreateDirectory(Path.Combine(s.Dir, "world", "playerdata"));
        File.WriteAllText(Path.Combine(s.Dir, "usercache.json"), $"[{{\"name\":\"Sam\",\"uuid\":\"{Sam}\",\"expiresOn\":\"2099-01-01 00:00:00 +0000\"}},{{\"name\":\"Kim\",\"uuid\":\"{Kim}\",\"expiresOn\":\"2099-01-01 00:00:00 +0000\"}}]");
        foreach (var id in new[] { Sam, Kim }) File.WriteAllText(Path.Combine(s.Dir, "world", "playerdata", id + ".dat"), "");
        Assert.False(JoinAsks.AsksFirst(s));
        await JoinAsks.SetAsync(s, true);
        Assert.True(JoinAsks.AsksFirst(s));
        Assert.Contains("Sam", Listed(s));
        Assert.Contains("Kim", Listed(s));
        await JoinAsks.SetAsync(s, false);
        Assert.False(JoinAsks.AsksFirst(s));
        Assert.Contains("Sam", Listed(s)); // the list stays for next time
    }

    [Fact]
    public async Task ADamagedListIsNeverWrittenOver()
    {
        var s = Server();
        var file = Path.Combine(s.Dir, "whitelist.json");
        File.WriteAllText(file, "[{\"uuid\": ");
        Assert.Throws<InvalidOperationException>(() => JoinAsks.AddToList(s, [(Sam, "Sam")]));
        Assert.Equal("[{\"uuid\": ", File.ReadAllText(file));
        s.Asks.Read($"[12:00:00] [User Authenticator #1/INFO]: UUID of player Sam is {Sam}");
        s.Asks.Read("[12:00:01] [Server thread/INFO]: Sam (/1.2.3.4:5) lost connection: You are not whitelisted on this server!");
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Asks.LetInAsync("Sam"));
        Assert.Single(s.Asks.Now); // still asking: nothing was done about it
    }

    [Theory]
    [InlineData("Sam_1", true)] [InlineData(".Kim", true)] [InlineData("Sam\nop Sam", false)] [InlineData("Sam\n", false)]
    [InlineData("..Kim", false)] [InlineData("@a", false)] [InlineData("", false)] [InlineData(null, false)]
    public void NamesThatAreSafeInACommand(string? name, bool ok) => Assert.Equal(ok, PlayerLines.IsName(name));

    // ---------- phones, voice chat and the map ----------

    static ServerInstance With(ServerInstance s, string connection, params (string id, int port)[] on)
    {
        s.UpdateConfig(c => { c.Connection = connection; c.ExtraPorts = on.ToDictionary(x => x.id, x => x.port); });
        return s;
    }

    [Fact]
    public void TheMapIsNeverOpenedToTheInternet()
    {
        var s = With(Server(), Connections.Router, (Extras.Bedrock, 19132), (Extras.Voice, 24454), (Extras.Map, 8100));
        Assert.Contains(s.Ports, p => p is { port: 19132, proto: "udp" });
        Assert.Contains(s.Ports, p => p is { port: 19132, proto: "tcp" });
        Assert.Contains(s.Ports, p => p is { port: 24454, proto: "udp" });
        Assert.DoesNotContain(s.Ports, p => p.port == 8100);
        var map = Extras.StatusOf(s, "203.0.113.9:25565", null).Single(e => e.Id == Extras.Map);
        Assert.Null(map.Address);
        Assert.NotNull(map.Problem);
    }

    [Fact]
    public void FriendsGetTheRightAddressForEachWay()
    {
        var s = With(Server(), Connections.Tailscale, (Extras.Bedrock, 19133), (Extras.Voice, 24454), (Extras.Map, 8101));
        var on = Extras.StatusOf(s, "100.64.0.1:25566", "192.168.1.5").ToDictionary(e => e.Id);
        Assert.Equal("100.64.0.1", on[Extras.Bedrock].Address);
        Assert.Equal("192.168.1.5", on[Extras.Bedrock].Local);
        Assert.Equal("http://100.64.0.1:8101", on[Extras.Map].Address);
        Assert.True(on.Values.All(e => e.Problem == null));
        With(s, Connections.Playit, (Extras.Bedrock, 19133), (Extras.Voice, 24454));
        on = Extras.StatusOf(s, "name.joinmc.link", null).ToDictionary(e => e.Id);
        Assert.NotNull(on[Extras.Bedrock].Problem);
        Assert.NotNull(on[Extras.Voice].Problem);
        s.UpdateConfig(c => c.ExtraAddresses = new() { [Extras.Voice] = "voice.ply.gg:1234" });
        Assert.Null(Extras.StatusOf(s, "name.joinmc.link", null).Single(e => e.Id == Extras.Voice).Problem);
    }

    [Fact]
    public void OnlyServersThatCanHaveThemOfferThem()
    {
        Assert.True(Extras.StatusOf(Server("fabric"), null, null).All(e => e.Fits));
        Assert.False(Extras.StatusOf(Server("vanilla"), null, null).Any(e => e.Fits));
        Assert.Equal([Extras.Voice, Extras.Map], Extras.StatusOf(Server("forge"), null, null).Where(e => e.Fits).Select(e => e.Id));
    }

    [Fact]
    public void SettingsFollowThePortsAndKeepTheRest()
    {
        var s = With(Server(), Connections.Playit, (Extras.Bedrock, 19140), (Extras.Voice, 24460), (Extras.Map, 8105));
        s.UpdateConfig(c => c.ExtraAddresses = new() { [Extras.Voice] = "voice.ply.gg:1234" });
        string At(params string[] p) => Path.Combine([s.Dir, "plugins", .. p]);
        Directory.CreateDirectory(At("voicechat")); Directory.CreateDirectory(At("BlueMap")); Directory.CreateDirectory(At("Geyser-Spigot"));
        File.WriteAllText(At("voicechat", "voicechat-server.properties"), "port=24454\nmax_voice_distance=48.0\n");
        File.WriteAllText(At("BlueMap", "core.conf"), "## Read this\naccept-download: false\ndata: \"bluemap\"\n");
        File.WriteAllText(At("BlueMap", "webserver.conf"), "enabled: true\nport: 8100\n");
        File.WriteAllText(At("Geyser-Spigot", "config.yml"), "java:\n  auth-type: online # who checks\n  other: online\n");
        Extras.WriteSettings(s);
        var voice = PropertiesFile.Load(At("voicechat", "voicechat-server.properties"));
        Assert.Equal("24460 voice.ply.gg:1234 48.0", $"{voice.Get("port")} {voice.Get("voice_host")} {voice.Get("max_voice_distance")}");
        Assert.Equal("## Read this\naccept-download: true\ndata: \"bluemap\"\n", File.ReadAllText(At("BlueMap", "core.conf")));
        Assert.Equal("enabled: true\nport: 8105\n", File.ReadAllText(At("BlueMap", "webserver.conf")));
        Assert.Equal("java:\n  auth-type: floodgate # who checks\n  other: online\n", File.ReadAllText(At("Geyser-Spigot", "config.yml")));
        // Another way of connecting needs no address for voice.
        s.UpdateConfig(c => c.Connection = Connections.Tailscale);
        Extras.WriteSettings(s);
        Assert.Equal("", PropertiesFile.Load(At("voicechat", "voicechat-server.properties")).Get("voice_host"));
    }

    [Fact]
    public void PhonesAreToldThisPcsAddressesOnlyBehindAnOpenRouter()
    {
        var s = With(Server(), Connections.Router, (Extras.Bedrock, 19132));
        IPAddress[] here = [IPAddress.Parse("192.168.1.5")];
        Assert.DoesNotContain(Extras.JavaArgs(s, () => here), a => a.Contains("Advertise"));
        s.UpdateConfig(c => { c.RouterPortsOpen = true; c.PublicAddress = "203.0.113.9"; });
        Assert.Contains("-DgeyserAdvertiseAddresses=203.0.113.9,192.168.1.5", Extras.JavaArgs(s, () => here));
        Assert.Empty(Extras.JavaArgs(Server(), () => here));
    }

    [Fact]
    public void AnExtraWhoseAddOnIsGoneIsForgotten()
    {
        var s = With(Server(), Connections.Tailscale, (Extras.Voice, 24454));
        Extras.Prepare(s, new Progress<string>());
        Assert.Empty(s.Config.ExtraPorts);
    }

    [Fact]
    public void UncheckedDownloadsAreRefused()
    {
        var sha = new string('a', 64);
        Assert.Equal(sha, Extras.FloodgateFile(JsonNode.Parse($"{{\"downloads\":{{\"spigot\":{{\"sha256\":\"{sha}\"}}}}}}"))?.sha256);
        Assert.Null(Extras.FloodgateFile(JsonNode.Parse("{\"downloads\":{\"spigot\":{\"name\":\"floodgate-spigot.jar\"}}}")));
        Assert.Null(Extras.FloodgateFile(null));
    }

    [Fact]
    public void ThePhonePartOfTheInviteHasAddressAndPortApart()
    {
        var f = new Invite.Facts("Home", Games.Minecraft, "Minecraft", Connections.Tailscale, "100.64.0.1:25566") { Mc = "1.21.4", BedrockPort = 19133, HomeAddress = "192.168.1.5" };
        var steps = Invite.OnPhone(f);
        Assert.Contains(steps, s => s.Copy == "100.64.0.1");
        Assert.Contains(steps, s => s.Copy == "19133");
        Assert.Contains("192.168.1.5", steps[0].Text);
        Assert.Contains("On a phone, tablet or console instead", Invite.Message(f));
        Assert.Contains("19133", Invite.Page(f));
        Assert.Empty(Invite.OnPhone(f with { BedrockPort = null }));
        Assert.DoesNotContain("phone, tablet", Invite.Page(f with { BedrockPort = null }));
    }

    [LiveFact]
    public async Task EveryExtraCanBeDownloaded()
    {
        foreach (var e in Extras.All)
            foreach (var slug in e.Slugs)
                foreach (var loader in e.Loaders.Where(l => slug != "floodgate" || ServerTypes.Get(l).AddonDir == "mods"))
                    Assert.True((await Modrinth.GameVersionsAsync(slug, ServerTypes.Get(loader).ModrinthLoaders)).Count > 0, $"{slug} on {loader}");
        Assert.NotNull(Extras.FloodgateFile(await Http.GetJsonAsync<JsonNode>(Extras.FloodgateBuild)));
    }
}

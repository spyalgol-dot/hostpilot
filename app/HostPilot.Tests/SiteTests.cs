using System.IO.Compression;
using System.Text.Json.Nodes;
using HostPilot.Core;
using Jint;

namespace HostPilot.Tests;

/// <summary>The website writes an invite's steps itself, from the link. They have to say the same as the app's own.</summary>
public sealed class SiteTests
{
    static Engine Site() => new Engine().Execute(File.ReadAllText(Path.Combine(TrustTests.SiteDir(), "invite.js")));

    [Fact]
    public void TheWebsiteWritesTheSameStepsAsTheApp()
    {
        var js = Site();
        foreach (var f in TrustTests.Kinds())
        {
            js.SetValue("raw", TrustTests.Inside(Invite.Link(f)).ToJsonString());
            js.Execute("""
                var invite = HostPilotInvite.read(JSON.parse(raw));
                var line = s => [s.title, s.text, s.copy || '', s.linkName || '', s.link || '', !!s.file].join('|');
                var steps = HostPilotInvite.steps(invite).map(line).join('\n'), phone = HostPilotInvite.phone(invite).map(line).join('\n');
                var troubles = HostPilotInvite.troubles(invite).map(t => t.sees + '|' + t.do).join('\n');
                """);
            Assert.Equal(Lines(Invite.Steps(f)), js.GetValue("steps").AsString());
            Assert.Equal(Lines(Invite.OnPhone(f)), js.GetValue("phone").AsString());
            Assert.Equal(string.Join('\n', Invite.Troubles(f).Select(t => $"{t.Sees}|{t.Do}")), js.GetValue("troubles").AsString());
        }

        static string Lines(List<Invite.Step> steps) => string.Join('\n', steps.Select(s => $"{s.Title}|{s.Text}|{s.Copy}|{s.LinkName}|{s.Link}|{(s.File ? "true" : "false")}"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"v":2,"n":"x","g":"minecraft","c":"playit","a":"a.b:1"}""")]
    [InlineData("""{"v":1,"n":"x","g":"minecraft","c":"playit","a":"call 0800 1234 now"}""")]
    [InlineData("""{"v":1,"n":"x","g":"minecraft","c":"somewhere","a":"a.b:1"}""")]
    [InlineData("""{"v":1,"n":{"a":1},"g":"minecraft","c":"playit","a":"a.b:1"}""")]
    public void ALinkThatIsNoInviteIsRefused(string raw) => Assert.True(Site().SetValue("raw", raw).Evaluate("HostPilotInvite.read(JSON.parse(raw)) === null").AsBoolean());

    [Fact]
    public void ALinkCantPointFriendsAnywhereElse()
    {
        var js = Site().SetValue("raw", """
            {"v":1,"n":"x","g":"minecraft","c":"tailscale","a":"pc.ts.net:1","mc":"1.21","k":"https://tailscale.com.evil.example/x","m":"https://evil.example/map","s":"x y","h":"javascript:1","o":[["a","b c"],"x",["ok","fine"]]}
            """);
        Assert.Equal("||||fine", js.Evaluate("(f => [f.key, f.map, f.sync, f.home, f.others.map(o => o.command).join()].join('|'))(HostPilotInvite.read(JSON.parse(raw)))").AsString());
    }

    static readonly Invite.Facts Modded = new("Été <b>", "minecraft", "Minecraft (Java)", "playit", "x.joinmc.link") { Mc = "1.21.4", Loader = "Fabric", NeedsMods = true, File = new("fabric-loader", "0.16.9", ["AANobbMI"]) };

    [Theory]
    [InlineData("q", "evil-loader:1")]
    [InlineData("q", "fabric-loader:1 2")]
    [InlineData("i", "AANobb/.")]
    [InlineData("i", "AANobbMIx")]
    [InlineData("mc", null)]
    public void AStrangeGameFileInALinkIsLeftOut(string key, string? value)
    {
        const string none = "HostPilotInvite.read(JSON.parse(raw)).file === null";
        var raw = TrustTests.Inside(Invite.Link(Modded));
        Assert.False(Site().SetValue("raw", raw.ToJsonString()).Evaluate(none).AsBoolean());
        raw[key] = value;
        Assert.True(Site().SetValue("raw", raw.ToJsonString()).Evaluate(none).AsBoolean());
    }

    const string Good = "var f = HostPilotInvite.read(JSON.parse(raw)), good = { primary: true, url: 'https://cdn.modrinth.com/data/a/versions/b/x%2B1.jar', filename: 'x+1.jar', size: 5, hashes: { sha1: 'a'.repeat(40), sha512: 'b'.repeat(128) } };";

    [Theory]
    [InlineData("""{"url":"https://evil.example/data/x.jar"}""")]
    [InlineData("""{"url":"https://cdn.modrinth.com.evil.example/data/x.jar"}""")]
    [InlineData("""{"filename":"../x.jar"}""")]
    [InlineData("""{"filename":"x.exe"}""")]
    [InlineData("""{"filename":5}""")]
    [InlineData("""{"size":"5"}""")]
    [InlineData("""{"hashes":{"sha1":"x","sha512":"y"}}""")]
    [InlineData("""{"hashes":null}""")]
    [InlineData("null")] // the mod itself is missing
    public void OnlyFilesFromModrinthGoInTheGameFile(string wrong)
    {
        var js = Site().SetValue("raw", TrustTests.Inside(Invite.Link(Modded)).ToJsonString()).SetValue("wrong", wrong).Execute(Good);
        Assert.Equal("AANobbMI mod", js.Evaluate("HostPilotInvite.mods(f, [{ id: 'AANobbMI', name: 'AANobbMI mod', files: [good] }])[0].name").AsString());
        Assert.True(js.Evaluate("var w = JSON.parse(wrong); HostPilotInvite.mods(f, w ? [{ id: 'AANobbMI', name: 'x', files: [{ ...good, ...w }] }] : [{ id: 'P7dR8mSH', files: [good] }]) === null").AsBoolean());
    }

    [Fact]
    public void TheWebsiteMakesTheSameGameFileAsTheApp()
    {
        var js = Site().SetValue("raw", TrustTests.Inside(Invite.Link(Modded)).ToJsonString()).Execute(Good);
        var bytes = js.Evaluate("HostPilotInvite.zip(HostPilotInvite.pack(f, HostPilotInvite.mods(f, [{ id: 'AANobbMI', name: 'x', files: [good] }]))).join()").AsString().Split(',').Select(byte.Parse).ToArray();
        using var zip = new ZipArchive(new MemoryStream(bytes));
        byte[] Read(string name) { using var from = zip.GetEntry(name)!.Open(); using var to = new MemoryStream(); from.CopyTo(to); return to.ToArray(); }
        Assert.Equal(Mods.ServerList(Modded.Name, Modded.Address!), Read("client-overrides/servers.dat"));
        var index = JsonNode.Parse(Read("modrinth.index.json"))!;
        Assert.Equal(("mods/x+1.jar", "1.21.4", "0.16.9", Modded.Name),
            ((string?)index["files"]![0]!["path"], (string?)index["dependencies"]!["minecraft"], (string?)index["dependencies"]!["fabric-loader"], (string?)index["name"]));
    }
}

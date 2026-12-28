using System.Text;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>What people have to trust: that an update is the real one, that a report gives nobody away, and that an invite link only holds the invite.</summary>
[Collection("modrinth")]
public sealed class TrustTests
{
    const string Sha = "25d4a14763e0e937a2411912fd4da96d3352bb62363008ca18cba48d27f900f4";

    static JsonNode Answer(string tag, string? digest) => new JsonObject
    {
        ["tag_name"] = tag, ["body"] = "Notes",
        ["assets"] = new JsonArray(
            new JsonObject { ["name"] = "hostpilot-link-1.jar", ["digest"] = "sha256:" + new string('0', 64), ["browser_download_url"] = "x", ["url"] = "x" },
            new JsonObject { ["name"] = Updater.Asset, ["digest"] = digest, ["size"] = 5L, ["browser_download_url"] = "https://github.com/spyalgol-dot/hostpilot/releases/download/v9.0.0/HostPilot-Setup.exe",
                ["url"] = "https://api.github.com/repos/spyalgol-dot/hostpilot/releases/assets/1" }),
    };

    [Fact]
    public void AnUpdateCarriesTheInstallersOwnFingerprint()
    {
        var r = Updater.Newer(Answer("v9.0.0", "sha256:" + Sha), new Version(0, 11, 0), false);
        Assert.NotNull(r);
        Assert.Equal(Sha, r!.Sha256);
        Assert.Equal("9.0.0", r.Version);
        Assert.Null(Updater.Newer(Answer("v0.11.0", "sha256:" + Sha), new Version(0, 11, 0), false));
        Assert.Null(Updater.Newer(null, new Version(0, 11, 0), false));
        Assert.Null(Updater.Newer(new JsonObject { ["tag_name"] = "v9.0.0" }, new Version(0, 11, 0), false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("md5:0123")]
    [InlineData("sha256:zz")]
    public void AnythingElseIsNoFingerprint(string? digest)
    {
        Assert.Null(Updater.Fingerprint(digest));
        Assert.Null(Updater.Newer(Answer("v9.0.0", digest), new Version(0, 11, 0), false)!.Sha256);
    }

    [Fact]
    public async Task NothingIsDownloadedWithoutAFingerprint()
    {
        var r = Updater.Newer(Answer("v9.0.0", null), new Version(0, 11, 0), false)!;
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Updater.InstallAsync(r, new Progress<string>()));
        Assert.Contains("fingerprint", e.Message);
        Assert.False(File.Exists(Path.Combine(Paths.Cache, "HostPilot-Setup-9.0.0.exe")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Updater.InstallAsync(r with { Sha256 = Sha, Url = "https://example.com/HostPilot-Setup.exe" }, new Progress<string>()));
    }

    static readonly ProblemReport.Private[] Known = [new("Sam Smith", "<you>"), new("Notch", "<player 1>"), new("SMP", "<server>")];

    [Theory]
    [InlineData(@"at C:\Users\Sam Smith\AppData\Local\x.txt", @"at C:\Users\<name>\AppData\Local\x.txt")]
    [InlineData(@"D:\Users\someone\Desktop", @"D:\Users\<name>\Desktop")]
    [InlineData("Notch[/84.12.7.9:51234] logged in", "<player 1>[/<address>:51234] logged in")]
    [InlineData("Notchy waved at NOTCH", "Notchy waved at <player 1>")]
    [InlineData("from 100.101.2.3 and fd7a:115c:a1e0::1 to 127.0.0.1", "from <address> and <address> to 127.0.0.1")]
    [InlineData("[12:30:45] [Server thread/INFO]: Done (3.2s)!", "[12:30:45] [Server thread/INFO]: Done (3.2s)!")]
    [InlineData("Paper 1.21.4 build 232, fabric-api 0.119.4+1.21.4", "Paper 1.21.4 build 232, fabric-api 0.119.4+1.21.4")]
    [InlineData("rcon.password=hunter22 ok", "rcon.password=<key> ok")]
    [InlineData("{\"token\": \"abcdef123456\"}", "{\"token\": <key>}")]
    [InlineData("Authorization: Bearer abc.def-ghi", "Authorization: Bearer <key>")]
    [InlineData("mail me at someone@example.co.uk now", "mail me at <email> now")]
    [InlineData("https://discord.com/api/webhooks/12/abC-d posted", "<key> posted")]
    [InlineData("join pc.tail1234.ts.net:25566", "join <address>:25566")]
    [InlineData("UUID of player Notch is 069a79f4-44e9-4726-a5be-fca90e38aaf5", "UUID of player <player 1> is <id>")]
    [InlineData("\u001b[31mred\u001b[0m §aok", "red ok")]
    public void AReportGivesNobodyAway(string line, string clean) => Assert.Equal(clean, ProblemReport.Clean(line, Known));

    [Fact]
    public void TheReportSaysWhatHappenedAndOnWhat()
    {
        var text = ProblemReport.Write("It stopped.\nTwice.", "0.13.0", null);
        Assert.StartsWith("What happened\nIt stopped.\nTwice.\n", text);
        Assert.Contains("HostPilot 0.13.0", text);
        if (Environment.UserName.Length > 1) Assert.DoesNotContain($"/{Environment.UserName}/", text);
    }

    [Fact]
    public void GitHubGetsATitleAndNothingPrivate()
    {
        var link = ProblemReport.Link("\n  Server at 84.12.7.9 won't start & stops  \nmore");
        Assert.StartsWith("https://github.com/spyalgol-dot/hostpilot/issues/new?title=", link);
        Assert.Contains(Uri.EscapeDataString("Server at <address> won't start & stops") + "&body=", link);
        Assert.True(ProblemReport.Link(new string('é', 4000)).Length < 1000);
    }

    /// <summary>One of each kind of invite. SiteTests has the website write the same steps from the link.</summary>
    internal static IEnumerable<Invite.Facts> Kinds()
    {
        var mc = new Invite.Facts("Island SMP", Games.Minecraft, "Minecraft (Java)", Connections.Playit, "abc.joinmc.link") { Mc = "1.21.4", Loader = "Paper" };
        foreach (var way in new[] { Connections.Tailscale, Connections.ZeroTier, Connections.Radmin, Connections.Playit, Connections.Router })
            foreach (var on in new[] { false, true })
            {
                var key = !on ? null : way switch { Connections.Tailscale => "https://login.tailscale.com/admin/invite/abc123", Connections.ZeroTier => "8056c2e21c000001", Connections.Radmin => "our network", _ => null };
                var f = mc with { Connection = way, Address = "pc.tail1.ts.net:25570", Key = key };
                yield return f;
                yield return f with { Loader = "Fabric", NeedsMods = true, Cracked = on, Voice = true, Whitelist = !on, Sleeps = on };
                yield return f with { Loader = "Fabric", NeedsMods = true, SyncAddress = "pc.tail1.ts.net:25570#amp2=ab12CD34ef", Cracked = on };
                yield return f with { Loader = "Fabric", NeedsMods = true, File = new("fabric-loader", "0.16.9", ["AANobbMI", "P7dR8mSH"]), Cracked = on, Voice = on };
                yield return f with { Loader = "NeoForge", NeedsMods = true, SyncAddress = "pc.tail1.ts.net:25570#amp2=ab12CD34ef", File = new("neoforge", "21.4.1", ["AANobbMI"]), Cracked = on };
                yield return f with { Voice = true, Whitelist = on, BedrockPort = 19132, HomeAddress = on ? "192.168.1.20" : null, Map = "http://pc.tail1.ts.net:8100/", Others = [("Creative & co", "creative"), ("Été", "ete")] };
            }
        foreach (var g in Games.All.Where(g => g.Id != Games.Minecraft && g.Id != Games.Lobby))
            yield return new("Vikings \"n\" <b>", g.Id, g.Name, Connections.Router, "1.2.3.4:2456") { Password = "mead hall", Sleeps = true };
        yield return new("Vikings", "custom", "Vintage Story", Connections.Tailscale, "pc.tail1.ts.net:42420");
    }

    internal static JsonNode Inside(string link)
    {
        var s = link[(link.IndexOf('#') + 1)..].Replace('-', '+').Replace('_', '/');
        return JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='))))!;
    }

    [Fact]
    public void TheLinkHoldsTheInviteAfterTheHash()
    {
        foreach (var f in Kinds())
        {
            var link = Invite.Link(f);
            Assert.StartsWith("https://spyalgol-dot.github.io/hostpilot/invite.html#", link);
            Assert.Matches("^[A-Za-z0-9_-]+$", link[(link.IndexOf('#') + 1)..]);
            Assert.Equal(f.Name, (string?)Inside(link)["n"]);
            Assert.True(link.Length < 1500);
        }
    }

    [Fact]
    public async Task ThereIsNoLinkWhileTheWebsiteIsntThere()
    {
        var real = Invite.SitePage;
        try
        {
            Invite.ForgetSite();
            Invite.SitePage = _ => throw new HttpRequestException("404");
            Assert.False(await Invite.SiteUpAsync());
            Invite.ForgetSite();
            Invite.SitePage = _ => Task.FromResult("<h1>Buy this domain</h1>");
            Assert.False(await Invite.SiteUpAsync());
            Invite.ForgetSite();
            Invite.SitePage = _ => Task.FromResult(File.ReadAllText(Path.Combine(SiteDir(), "invite.html")));
            Assert.True(await Invite.SiteUpAsync());
        }
        finally { Invite.SitePage = real; Invite.ForgetSite(); }
    }

    internal static string SiteDir([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "site");
}

using System.IO.Compression;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>The invite a host sends a friend: the right steps for each way of joining, and a page that can't be turned against the friend.</summary>
[Collection("modrinth")]
public sealed class InviteTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-invite-").FullName;
    readonly Func<ServerInstance, List<Mods.Installed>, CancellationToken, Task<JsonObject>> _facts = Mods.ModrinthFacts;

    public void Dispose() { Mods.ModrinthFacts = _facts; Directory.Delete(_dir, true); }

    static readonly Invite.Facts Paper = new("Island SMP", "minecraft", "Minecraft (Java)", "tailscale", "host.tail1.ts.net") { Mc = "1.21.4", Loader = "Paper" };

    static string Titles(Invite.Facts f) => string.Join(" > ", Invite.Steps(f).Select(s => s.Title));

    [Fact]
    public void EachWayOfConnectingGetsItsOwnSteps()
    {
        Assert.Equal("Install Tailscale > Ask for the share > Start Minecraft 1.21.4 > Join the server", Titles(Paper));
        Assert.Equal("Install Tailscale > Accept the share > Start Minecraft 1.21.4 > Join the server", Titles(Paper with { Key = "https://login.tailscale.com/admin/invite/abc" }));
        Assert.Equal("Install ZeroTier > Join the network > Start Minecraft 1.21.4 > Join the server", Titles(Paper with { Connection = "zerotier" }));
        Assert.Equal("Install Radmin VPN > Join the network > Start Minecraft 1.21.4 > Join the server", Titles(Paper with { Connection = "radmin" }));
        // Nothing to install for these two.
        Assert.Equal("Start Minecraft 1.21.4 > Join the server", Titles(Paper with { Connection = "playit" }));
        Assert.Equal("Start Minecraft 1.21.4 > Join the server", Titles(Paper with { Connection = "router" }));
        Assert.Equal("Join in Valheim > Type the password", Titles(new("Vikings", "valheim", "Valheim", "router", "1.2.3.4:2456") { Password = "mead-hall" }));
    }

    [Fact]
    public void ModsAndTheWhitelistAddTheirSteps()
    {
        var f = Paper with { Connection = "playit", Loader = "Fabric", NeedsMods = true, Whitelist = true };
        Assert.Equal("Add the mods for Minecraft 1.21.4 > Knock first > Join the server", Titles(f));
        Assert.Contains("Minecraft 1.21.4 with Fabric mods", Invite.Message(f));
        Assert.DoesNotContain("TLauncher", Invite.Message(f));
        Assert.Contains("TLauncher", Invite.Message(f with { Cracked = true }));
    }

    [Fact]
    public void ThePageHoldsNothingThatRuns()
    {
        var page = Invite.Page(Paper with { Name = "<img src=x onerror=alert(1)>", Address = "\"><script>alert(1)</script>", Key = "https://login.tailscale.com/a?b=1&c=\"" });
        Assert.DoesNotContain("<img", page);
        Assert.DoesNotContain("<script>alert", page);
        Assert.DoesNotContain("c=\"\"", page);
        Assert.Contains("default-src 'none'", page);
        Assert.DoesNotContain("{title}", page);
    }

    [Theory]
    [InlineData("tailscale", "https://login.tailscale.com/admin/invite/abc", true)]
    [InlineData("tailscale", "http://login.tailscale.com/admin/invite/abc", false)]
    [InlineData("tailscale", "https://login.tailscale.com.evil.example/x", false)]
    [InlineData("tailscale", "https://me@login.tailscale.com/x", false)]
    [InlineData("tailscale", "javascript:alert(1)", false)]
    [InlineData("zerotier", "8056C2E21C000001", true)]
    [InlineData("zerotier", "8056c2e21c00000", false)]
    [InlineData("radmin", "my friends", true)]
    [InlineData("playit", "anything", false)]
    public void OnlyWhatFitsIsKept(string way, string key, bool ok)
    {
        if (ok) Assert.True(Invite.CleanKey(way, key).Length > 0);
        else Assert.Throws<InvalidOperationException>(() => { Invite.CleanKey(way, key); });
        Assert.Equal("", Invite.CleanKey(way, "  "));
    }

    [Fact]
    public void TheFileNameWorksOnWindows()
    {
        Assert.Equal("Join Bob s 1 2 server.html", Invite.FileName("Bob:s 1/2 server?"));
        Assert.Equal("Join the server.html", Invite.FileName("..."));
    }

    [Fact]
    public async Task FriendsNeedModsOnlyWhenOneRunsOnTheirSide()
    {
        void Jar(string file, string id, string env = "*")
        {
            Directory.CreateDirectory(Path.Combine(_dir, "mods"));
            using var zip = ZipFile.Open(Path.Combine(_dir, "mods", file), ZipArchiveMode.Create);
            using var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            w.Write($$"""{"id":"{{id}}","environment":"{{env}}"}""");
        }
        new ServerConfig { Name = "s", Loader = "fabric", McVersion = "1.21.4" }.Save(_dir);
        var s = new ServerInstance(_dir, new Hub());
        Assert.False(await Mods.FriendsNeedModsAsync(s));

        Jar("api.jar", "fabric-api"); Jar("srv.jar", "srv", "server");
        Mods.ModrinthFacts = (_, _, _) => throw new HttpRequestException("offline");
        Assert.False(await Mods.FriendsNeedModsAsync(s)); // nothing to ask about

        Jar("lithium.jar", "lithium");
        Assert.True(await Mods.FriendsNeedModsAsync(s)); // offline: better a file too many than a friend who can't join
        Mods.ModrinthFacts = (_, _, _) => Task.FromResult(new JsonObject { ["lithium.jar"] = new JsonObject { ["clientSide"] = "optional" } });
        Assert.False(await Mods.FriendsNeedModsAsync(s));

        Jar("create.jar", "create");
        Mods.ModrinthFacts = (_, _, _) => Task.FromResult(new JsonObject
        {
            ["lithium.jar"] = new JsonObject { ["clientSide"] = "optional" }, ["create.jar"] = new JsonObject { ["clientSide"] = "required" },
        });
        Assert.True(await Mods.FriendsNeedModsAsync(s));
    }

    [Fact]
    public async Task SavingMakesOnePageAndReplacesTheOldOne()
    {
        new ServerConfig { Name = "Old name", Loader = "paper", McVersion = "1.21.4", Connection = "playit", PublicAddress = "x.joinmc.link" }.Save(_dir);
        var s = new ServerInstance(_dir, new Hub());
        var log = new Progress<string>();
        var dir = await Invite.SaveAsync(s, log);
        try
        {
            s.UpdateConfig(c => c.Name = "New name");
            await Invite.SaveAsync(s, log);
            Assert.Equal("Join New name.html", Path.GetFileName(Assert.Single(Directory.GetFiles(dir))));
            Assert.Contains("x.joinmc.link", File.ReadAllText(Path.Combine(dir, "Join New name.html")));
            s.UpdateConfig(c => c.PublicAddress = null);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Invite.SaveAsync(s, log));
        }
        finally { Directory.Delete(dir, true); }
    }
}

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
    readonly Func<string[], CancellationToken, Task<JsonObject>> _files = Mods.PublishedFiles;

    public void Dispose() { (Mods.ModrinthFacts, Mods.PublishedFiles) = (_facts, _files); Directory.Delete(_dir, true); }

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

    /// <summary>A Fabric server friends join with mods.</summary>
    ServerInstance Modded()
    {
        new ServerConfig { Name = "Is/land <SMP>", Loader = "fabric", LoaderVersion = "0.16.9", McVersion = "1.21.4", Connection = "playit", PublicAddress = "x.joinmc.link" }.Save(_dir);
        Directory.CreateDirectory(Path.Combine(_dir, "mods"));
        Mods.ModrinthFacts = (_, _, _) => Task.FromResult(new JsonObject());
        return new ServerInstance(_dir, new Hub());
    }

    /// <summary>A mod's jar in the server's folder; gives its SHA-1.</summary>
    string Jar(string id, byte[]? extra = null)
    {
        var path = Path.Combine(_dir, "mods", $"{id}.jar");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open())) w.Write($$"""{"schemaVersion":1,"id":"{{id}}","name":"{{id}} mod","version":"1.0"}""");
            if (extra != null) using (var w = zip.CreateEntry("extra").Open()) w.Write(extra);
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    static JsonObject Published(string id, string sha1) => new()
    {
        ["id"] = id,
        ["files"] = new JsonArray(new JsonObject { ["primary"] = true, ["url"] = $"https://cdn.modrinth.com/data/a/versions/{id}/x.jar", ["size"] = 5, ["hashes"] = new JsonObject { ["sha1"] = sha1, ["sha512"] = "ab" } }),
    };

    static byte[] Bytes(ZipArchive zip, string name)
    {
        using var from = zip.GetEntry(name)!.Open();
        using var to = new MemoryStream();
        from.CopyTo(to);
        return to.ToArray();
    }

    [Fact]
    public async Task ThePageHoldsTheWholeGame()
    {
        var s = Modded();
        var sha = Jar("known");
        Jar("own");
        Mods.PublishedFiles = (_, _) => Task.FromResult(new JsonObject { [sha] = Published("AANobbMI", sha) });
        var dir = await Invite.SaveAsync(s, new Progress<string>());
        try
        {
            var page = File.ReadAllText(Directory.GetFiles(dir, "*.html").Single());
            Assert.Empty(Directory.GetFiles(dir, "*.mrpack")); // nothing else to send
            var held = System.Text.RegularExpressions.Regex.Match(page, "id=\"game\"[^>]*>([^<]+)</script>").Groups[1].Value;
            using var zip = new ZipArchive(new MemoryStream(Convert.FromBase64String(held)));
            Assert.Equal(["client-overrides/servers.dat", "modrinth.index.json", "overrides/mods/own.jar"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            Assert.Equal(Mods.ServerList("Is/land <SMP>", "x.joinmc.link"), Bytes(zip, "client-overrides/servers.dat"));
            Assert.Equal("0.16.9", (string?)JsonNode.Parse(Bytes(zip, "modrinth.index.json"))!["dependencies"]!["fabric-loader"]);
            // Shown before anyone presses the button, with what isn't from Modrinth marked.
            Assert.Contains("in it: 2 mods", page);
            Assert.Contains("<li>known mod</li>", page);
            Assert.Contains("<li>own mod (from the host's PC)</li>", page);
            Assert.DoesNotContain("<SMP>", page);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ABigPackGoesNextToThePage()
    {
        var s = Modded();
        var big = new byte[8 << 20];
        new Random(1).NextBytes(big); // can't be squeezed
        Jar("huge", big);
        Mods.PublishedFiles = (_, _) => Task.FromResult(new JsonObject());
        var dir = await Invite.SaveAsync(s, new Progress<string>());
        try
        {
            Assert.Single(Directory.GetFiles(dir, "*.mrpack"));
            var page = File.ReadAllText(Directory.GetFiles(dir, "*.html").Single());
            Assert.DoesNotContain("id=\"game\"", page);
            Assert.Contains("The host sends a file ending in .mrpack", page);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task TheLinkBringsTheModsOnlyWhenModrinthHasThemAll()
    {
        var s = Modded();
        var sha = Jar("known");
        var f = Paper with { Loader = "Fabric", NeedsMods = true };
        async Task<Invite.GameFile?> File_(Func<Task<JsonObject>> answer)
        {
            Mods.PublishedFiles = (_, _) => answer();
            return (await Invite.WithFileAsync(s, f)).File;
        }
        Task<JsonObject> As(string id) => Task.FromResult(new JsonObject { [sha] = Published(id, sha) });
        var file = (await File_(() => As("AANobbMI")))!;
        Assert.Equal(("fabric-loader", "0.16.9", "AANobbMI"), (file.Loader, file.Build, string.Join(",", file.Versions)));
        Assert.Null(await File_(() => As("not an id")));
        Assert.Null(await File_(() => throw new HttpRequestException("offline")));
        Assert.Null(await File_(() => Task.FromResult(new JsonObject { [sha] = Published("AANobbMI", new string('1', 40)) }))); // this jar isn't the version's own file
        Jar("own");
        Assert.Null(await File_(() => As("AANobbMI")));
        Assert.Null((await Invite.WithFileAsync(s, Paper)).File); // friends need no mods
    }

    [Fact]
    public void TheGamesListOfServersIsPlainNbt() => Assert.Equal(
        Convert.FromHexString("0A0000" + "090007" + "73657276657273" + "0A00000001" + "080004" + "6E616D65" + "0002" + "C3A9" + "080002" + "6970" + "0003" + "613A31" + "0000"),
        Mods.ServerList("é", "a:1"));
}

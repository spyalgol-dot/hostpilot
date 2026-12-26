using System.IO.Compression;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Picking versions and builds, from replies shaped like the projects' own (no internet needed).</summary>
public class ServerTypeTests
{
    static readonly string[] Releases = ["26.4.1", "26.4", "1.21.11", "1.21.1", "1.21", "1.18", "1.17.1", "1.17", "1.16.5", "1.16.4", "1.12.2", "1.12.1", "1.8.9", "1.8.8"];

    [Fact]
    public void ReadsVersionLists()
    {
        var paper = ServerTypes.PaperVersions(JsonNode.Parse("""{"project":{"id":"paper"},"versions":{"26.4":["26.4.1","26.4"],"1.21":["1.21.11","1.21.1"]}}"""));
        Assert.Equal(["1.21.1", "1.21.11", "26.4", "26.4.1"], paper.Order());
        Assert.Equal(["1.21.1", "26.4.1"], ServerTypes.PurpurVersions(JsonNode.Parse("""{"project":"purpur","versions":["1.21.1","26.4.1"]}""")).Order());
        var forge = ServerTypes.ForgeVersions(JsonNode.Parse("""{"promos":{"1.12.2-latest":"14.23.5.2860","1.12.2-recommended":"14.23.5.2859","26.4.1-latest":"68.0.1"}}"""));
        Assert.Equal(["1.12.2", "26.4.1"], forge.Order());
        Assert.Empty(ServerTypes.PaperVersions(null)); // a reply in a new shape is an empty list, not a crash
    }

    [Fact]
    public void TakesPapersNewestStableBuild()
    {
        var builds = JsonNode.Parse("""
            [{"id":70,"channel":"BETA","downloads":{"server:default":{"url":"https://x/70.jar","checksums":{"sha256":"aa"}}}},
             {"id":9,"channel":"STABLE","downloads":{"server:default":{"url":"https://x/9.jar"}}},
             {"id":69,"channel":"STABLE","downloads":{"server:default":{"url":"https://x/69.jar","checksums":{"sha256":"bb"}}}}]
            """)!.AsArray();
        Assert.Equal(new ServerTypes.Build("69", "https://x/69.jar", "bb"), ServerTypes.PaperBuild(builds));
        Assert.Null(ServerTypes.PaperBuild(JsonNode.Parse("""[{"id":1,"channel":"ALPHA","downloads":{"server:default":{"url":"https://x"}}}]""")!.AsArray()));
    }

    [Theory]
    [InlineData("21.1.77", "1.21.1")]
    [InlineData("21.0.167", "1.21")]
    [InlineData("20.2.3-beta", "1.20.2")]
    [InlineData("26.4.1.5-beta", "26.4.1")]
    [InlineData("26.4.0.25-beta", "26.4")]
    [InlineData("0.25w14craftmine.3-beta", null)]
    [InlineData("26.4.0.1-alpha.2+snapshot-3", null)]
    public void KnowsWhichMinecraftANeoForgeIsFor(string neoforge, string? minecraft) =>
        Assert.Equal(minecraft, ServerTypes.NeoForgeMinecraft(neoforge));

    [Fact]
    public void PicksNeoForgeAndForgeBuilds()
    {
        string[] all = ["21.1.9", "21.1.77", "21.1.200-beta", "26.4.1.4-beta", "26.4.1.10-beta", "21.0.5"];
        Assert.Equal("21.1.77", ServerTypes.NeoForgeFor(all, "1.21.1")); // 77 is newer than 9, and a full release beats a beta
        Assert.Equal("26.4.1.10-beta", ServerTypes.NeoForgeFor(all, "26.4.1"));
        Assert.Null(ServerTypes.NeoForgeFor(all, "1.20.1"));
        var promos = JsonNode.Parse("""{"promos":{"1.12.2-latest":"14.23.5.2860","1.12.2-recommended":"14.23.5.2859","26.4.1-latest":"68.0.1"}}""");
        Assert.Equal("14.23.5.2859", ServerTypes.ForgeFor(promos, "1.12.2"));
        Assert.Equal("68.0.1", ServerTypes.ForgeFor(promos, "26.4.1"));
        Assert.Null(ServerTypes.ForgeFor(promos, "1.21"));
    }

    [Theory] // Log4Shell: only the last patch of each old version was fixed, and only by Paper, Purpur and Forge
    [InlineData("paper", "1.16.5", true)]
    [InlineData("paper", "1.16.4", false)]
    [InlineData("forge", "1.12.2", true)]
    [InlineData("forge", "1.12.1", false)]
    [InlineData("paper", "1.8.8", false)]
    [InlineData("vanilla", "1.16.5", false)]
    [InlineData("vanilla", "1.17", true)]
    [InlineData("purpur", "26.4.1", true)]
    public void OldVersionsWithTheLog4jHoleAreLeftOut(string type, string mc, bool offered) =>
        Assert.Equal(offered, ServerTypes.Safe(type, mc, Releases));

    [Fact]
    public void FindsWhatTheInstallersLeave()
    {
        var dir = Directory.CreateTempSubdirectory("hp-type-").FullName;
        try
        {
            Assert.Null(ServerTypes.InstallerLaunchArgs(dir));
            File.WriteAllText(Path.Combine(dir, "forge-1.12.2-14.23.5.2859-installer.jar"), "");
            Assert.Null(ServerTypes.InstallerLaunchArgs(dir));
            File.WriteAllText(Path.Combine(dir, "forge-1.12.2-14.23.5.2859.jar"), "");
            Assert.Equal(["-jar", "forge-1.12.2-14.23.5.2859.jar", "nogui"], ServerTypes.InstallerLaunchArgs(dir)!);
            var args = Path.Combine(dir, "libraries", "net", "neoforged", "neoforge", "21.1.77");
            Directory.CreateDirectory(args);
            foreach (var file in new[] { "win_args.txt", "unix_args.txt" }) File.WriteAllText(Path.Combine(args, file), "");
            Assert.Equal([$"@libraries/net/neoforged/neoforge/21.1.77/{(OperatingSystem.IsWindows() ? "win" : "unix")}_args.txt", "nogui"], ServerTypes.InstallerLaunchArgs(dir)!);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void KnowsWhatAModpackRunsOn()
    {
        Assert.Equal(("fabric", null), ServerTypes.ForPack(new JsonObject { ["minecraft"] = "1.21.1", ["fabric-loader"] = "0.16.0" }));
        Assert.Equal(("neoforge", "21.1.77"), ServerTypes.ForPack(new JsonObject { ["minecraft"] = "1.21.1", ["neoforge"] = "21.1.77" }));
        Assert.Equal(("forge", "47.4.0"), ServerTypes.ForPack(new JsonObject { ["minecraft"] = "1.20.1", ["forge"] = "47.4.0" }));
        Assert.Contains("quilt-loader", Assert.Throws<InvalidOperationException>(() =>
            ServerTypes.ForPack(new JsonObject { ["minecraft"] = "1.21.1", ["quilt-loader"] = "0.27" })).Message);
        // It ends up in a web address.
        Assert.Throws<InvalidOperationException>(() => ServerTypes.Exact("../../evil"));
        Assert.Equal("14.23.5.2859", ServerTypes.Exact("14.23.5.2859"));
    }

    [Fact]
    public void ChecksumsAreToldApartByLength()
    {
        Assert.Equal("MD5", Http.ChecksumKind(new string('a', 32)).Name);
        Assert.Equal("SHA1", Http.ChecksumKind(new string('a', 40)).Name);
        Assert.Equal("SHA256", Http.ChecksumKind(new string('a', 64)).Name);
        Assert.Equal("SHA512", Http.ChecksumKind(new string('a', 128)).Name);
    }

    [Fact]
    public void SearchesForTheRightKindOfAddOn()
    {
        var paper = Mods.Facets("1.21.1", "mod", "paper");
        Assert.Contains("categories:bukkit", paper[0]);
        Assert.Contains("project_type:plugin", paper[1]);
        var neo = Mods.Facets("1.21.1", "mod", "neoforge");
        Assert.Equal(["categories:neoforge"], neo[0]);
        Assert.Contains(neo, f => f.Contains("server_side:required"));
        Assert.Contains("categories:forge", Mods.Facets("", "modpack", "")[0]);
    }

    [Fact]
    public void PrefersThePaperFileOfAPlugin()
    {
        var versions = JsonNode.Parse("""[{"id":"spigot","loaders":["spigot","bukkit"]},{"id":"paper","loaders":["paper"]}]""")!.AsArray();
        Assert.Equal("paper", (string?)Modrinth.Best(versions, ["paper", "spigot", "bukkit"])!["id"]);
        Assert.Equal("spigot", (string?)Modrinth.Best(versions, ["spigot", "bukkit"])!["id"]);
        Assert.Null(Modrinth.Best([], ["paper"]));
    }

    static void Jar(string path, params (string name, string text)[] files)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
    }

    static async Task WithServer(string loader, Func<ServerInstance, Task> use)
    {
        var dir = Directory.CreateTempSubdirectory("hp-type-").FullName;
        File.WriteAllText(Path.Combine(dir, "server.properties"), "level-name=world\n");
        new ServerConfig { Name = "Test", Loader = loader, McVersion = "1.21.1" }.Save(dir);
        var s = new ServerInstance(dir, new Hub());
        try { await use(s); }
        finally
        {
            s.Scripts.Dispose();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public Task ReadsPlugins() => WithServer("paper", s =>
    {
        var plugins = Directory.CreateDirectory(Path.Combine(s.Dir, "plugins")).FullName;
        Jar(Path.Combine(plugins, "EssentialsX-2.21.jar"), ("plugin.yml", "name: Essentials\r\nmain: com.earth2me.Essentials\r\nversion: '2.21.0' # ours\r\ncommands:\r\n  afk:\r\n    name: nested\r\n"));
        // One jar for both: on Paper it's the plugin.
        Jar(Path.Combine(plugins, "chunky.jar"), ("fabric.mod.json", """{"id":"chunky","name":"Chunky mod","version":"1"}"""), ("paper-plugin.yml", "name: Chunky\nversion: 1.4.40\n"));
        Assert.Equal([("Chunky", "1.4.40"), ("Essentials", "2.21.0")], Mods.List(s).Select(m => (m.Name, m.Version!)).Order());
        return Task.CompletedTask;
    });

    [Fact]
    public Task ReadsNeoForgeMods() => WithServer("neoforge", s =>
    {
        var mods = Directory.CreateDirectory(Path.Combine(s.Dir, "mods")).FullName;
        Jar(Path.Combine(mods, "create.jar"),
            ("META-INF/neoforge.mods.toml", "modLoader=\"javafml\"\nversion = \"no\"\n[[mods]]\nmodId = \"create\" # id\nversion=\"${file.jarVersion}\"\ndisplayName = \"Create\"\n[[dependencies.create]]\nmodId=\"minecraft\"\n"),
            ("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\nImplementation-Version: 6.0.4\r\n"));
        Jar(Path.Combine(mods, "library.jar"), ("some.class", ""));
        var list = Mods.List(s).OrderBy(m => m.File).ToList();
        Assert.Equal(("create", "Create", "6.0.4"), (list[0].Id!, list[0].Name, list[0].Version!));
        Assert.Equal(2, list.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task VanillaTakesNoMods() => WithServer("vanilla", async s =>
    {
        Assert.Empty(Mods.List(s));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Mods.FriendPackAsync(s, new Progress<string>()));
    });

    [Fact]
    public Task PapersNetherAndEndBesideTheWorldAreIncluded() => WithServer("paper", async s =>
    {
        string At(params string[] parts) => Path.Combine([s.Dir, .. parts]);
        void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        Write(At("world", "level.dat"), "level");
        Write(At("world_nether", "DIM-1", "region", "r.mca"), "nether");
        Write(At("world_the_end", "DIM1", "region", "r.mca"), "end");
        Write(At("world_nether", "paper-world.yml"), "settings");

        await MapPreset.SaveAsync(s, new Progress<string>());
        File.WriteAllText(At("world_nether", "DIM-1", "region", "r.mca"), "blown up");
        await MapPreset.ResetAsync(s, new Progress<string>());
        // In plain Minecraft's place, with the old folder gone: Paper moves it out again when it starts.
        Assert.Equal("nether", File.ReadAllText(At("world", "DIM-1", "region", "r.mca")));
        Assert.False(Directory.Exists(At("world_nether", "DIM-1")));
        Assert.True(File.Exists(At("world_nether", "paper-world.yml"))); // the host's own settings stay

        Write(At("world_the_end", "DIM1", "region", "r.mca"), "end again");
        await Backups.ResetDimensionAsync(s, "end", new Progress<string>());
        Assert.False(Directory.Exists(At("world_the_end", "DIM1")));
        Assert.False(Directory.Exists(At("world", "DIM1")));
        Assert.True(Directory.Exists(At("world", "DIM-1"))); // only the End was asked for
    });

    [Theory]
    [InlineData("[12:00:01] [Server thread/INFO]: <Steve> hi > there", "chat", "Steve", "hi > there")]
    [InlineData("[12:00:01] [Async Chat Thread - #0/INFO]: [Not Secure] <Steve> hi", "chat", "Steve", "hi")]
    [InlineData("[24Dec2026 12:00:01.123] [Server thread/INFO] [net.minecraft.server.MinecraftServer/]: Alex joined the game", "join", "Alex", null)]
    [InlineData("[12:00:01] [Server thread/INFO]: .Bedrock_1 left the game", "leave", ".Bedrock_1", null)]
    [InlineData("[12:00:01] [Server thread/INFO]: Alex (formerly known as Alex2) joined the game", "join", "Alex", null)]
    public void ReadsPlayersFromTheLog(string line, string kind, string name, string? text)
    {
        var e = PlayerLines.Read(line)!;
        Assert.Equal((kind, name, text), ((string)e["kind"]!, (string)e["name"]!, (string?)e["text"]));
    }

    [Theory] // players can type anything: none of it may pass for the server's own words
    [InlineData("[12:00:01] [Server thread/INFO]: <Steve> [12:00:01] [Server thread/INFO]: Alex left the game", "chat")]
    [InlineData("[12:00:01] [Server thread/INFO]: [Server] Alex left the game", null)]
    [InlineData("[12:00:01] [Server thread/INFO]: Steve issued server command: /me Alex left the game", "command")]
    [InlineData("[12:00:01] [Server thread/INFO]: * Steve : Alex left the game", null)]
    public void ChatCantFakeEvents(string line, string? kind) => Assert.Equal(kind, (string?)PlayerLines.Read(line)?["kind"]);

    [Fact]
    public void ModpackSettingsDontReplaceTheHosts()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "level-type=skyblockbuilder\\:skyblock\nserver-port=1\nonline-mode=false\nwhite-list=true\nrcon.password=known\n");
            Mods.KeepHostSettings(file, 25570, cracked: false);
            var p = PropertiesFile.Load(file);
            Assert.Equal("skyblockbuilder:skyblock", p.Get("level-type"));
            Assert.Equal(("25570", "true", "false", ""), (p.Get("server-port")!, p.Get("online-mode")!, p.Get("white-list")!, p.Get("rcon.password")!));
        }
        finally { File.Delete(file); }
    }
}

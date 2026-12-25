using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Settings files as forms, the plugin site Hangar, and friends' mods that stay current.</summary>
[Collection("modrinth")]
public sealed class ModSettingsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-modset-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    ServerInstance Server(string loader, params (string path, string text)[] files)
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "server.properties"), "online-mode=true\n");
        new ServerConfig { Name = "Test", McVersion = "1.21.4", Loader = loader, LoaderVersion = "0.16.9" }.Save(dir);
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, path))!);
            File.WriteAllText(Path.Combine(dir, path), text);
        }
        return new ServerInstance(dir, new Hub());
    }

    static string Show(List<ModSettings.Setting> all) => string.Join("; ", all.Select(x => $"{string.Join('.', x.Path)}={x.Value} ({x.Kind})"));

    const string Toml = "#General\r\n[general]\r\n\t#How far it looks.\r\n\t#Range: 1 ~ 16\r\n\tradius = 4\r\n\t#Range: > 0.5\r\n\tspeed = 1.5 # fast\r\n\t#Allowed Values: LOW, HIGH\r\n\tlevel = \"LOW\"\r\n\tlist = [\"a = b\",\r\n\t\t\"c\"]\r\n\ton = true\r\n\ttext = '''\r\nx = 1\r\n'''\r\n\twhen = 2024-01-01\r\n\tpath = 'C:\\\\maps'\r\n[general.deep]\r\n\tname = \"a \\\"b\\\" # c\"\r\n";
    const string Yaml = "# Top of the file\n\nsettings:\n  # Speed of mobs\n  # in blocks\n  speed: 1.5   # keep\n  enabled: true\n  prefix: '&aHi, it''s'\n  plain: some words\n  worlds:\n  - world\n  - name: x\n    deep: 1\n  empty:\n  long: |\n    not: a setting\n  sub:\n    count: 3\n    legacy: yes\nlast: \"5\"\n";
    const string Hocon = "# Web server\nport: 8100\nenabled: true\nroot = \"web/files\"\nlog { file: \"a.log\", append: false }\nlist: [ 1, { a: 2 } ]\nroot-address: 0.0.0.0\nurl: ${other}\n";
    const string Json5 = "{\n  // How many\n  \"count\": 3,\n  /* Say hi */\n  greet: 'it\\'s',\n  \"list\": [1, {\"x\": true}],\n  \"in\": { \"on\": false, \"none\": null, \"text\": \"a\\\\b\" },\n}\n";

    [Fact]
    public void EachKindOfFileReadsAsSwitchesNumbersAndTexts()
    {
        var toml = ModSettings.Read(Toml, ".toml");
        Assert.Equal("general.radius=4 (whole); general.speed=1.5 (number); general.level=LOW (text); general.on=true (switch); general.path=C:\\\\maps (text); general.deep.name=a \"b\" # c (text)", Show(toml));
        Assert.Equal((1d, 16d, "How far it looks."), (toml[0].Min!.Value, toml[0].Max!.Value, toml[0].About!));
        Assert.Equal(0.5, toml[1].Min!.Value);
        Assert.Equal("LOW HIGH", string.Join(" ", toml[2].Options!));
        var yaml = ModSettings.Read(Yaml, ".yml");
        Assert.Equal("settings.speed=1.5 (number); settings.enabled=true (switch); settings.prefix=&aHi, it's (text); settings.plain=some words (text); settings.sub.count=3 (whole); last=5 (text)", Show(yaml));
        Assert.Equal("Speed of mobs in blocks", yaml[0].About);
        Assert.Equal("port=8100 (whole); enabled=true (switch); root=web/files (text); log.file=a.log (text); log.append=false (switch); root-address=0.0.0.0 (text)", Show(ModSettings.Read(Hocon, ".conf")));
        Assert.Equal("count=3 (whole); greet=it's (text); in.on=false (switch); in.text=a\\b (text)", Show(ModSettings.Read(Json5, ".json5")));
        Assert.Equal("a=1 (whole); b.c=x y (text); url=http://x (text)", Show(ModSettings.Read("#c\na=1\nb.c = x y\nurl=http\\://x\n", ".properties")));
        Assert.Empty(ModSettings.Read("{ broken", ".json"));
    }

    [Theory]
    [InlineData(".toml", Toml)]
    [InlineData(".yml", Yaml)]
    [InlineData(".conf", Hocon)]
    [InlineData(".json5", Json5)]
    [InlineData(".properties", "#c\r\na=1\r\n b.c = x y\r\non=true\r\n")]
    public void EveryValueCanChangeAndNothingElseMoves(string type, string text)
    {
        var before = ModSettings.Read(text, type);
        foreach (var x in before)
        {
            var value = x.Kind switch { "switch" => x.Value == "true" ? "false" : "true", "whole" => "7", "number" => "2.25", _ => x.Options?[^1] ?? "it's \"new\": #1, \\ {x} é" };
            var next = ModSettings.Change(text, type, new() { [x.Id] = value });
            Assert.Equal(value, ModSettings.Read(next, type)[x.Id].Value);
            // Only that one place is different, and going back gives the same settings.
            Assert.Equal(text[..x.At], next[..x.At]);
            Assert.Equal(text[(x.At + x.Length)..], next[^(text.Length - x.At - x.Length)..]);
            Assert.Equal(Show(before), Show(ModSettings.Read(ModSettings.Change(next, type, new() { [x.Id] = x.Value }), type)));
        }
        var all = before.ToDictionary(x => x.Id, x => x.Kind switch { "switch" => "false", "whole" => "2", "number" => "3.5", _ => x.Options?[0] ?? "true" });
        Assert.Equal(string.Join("|", all.Values), string.Join("|", ModSettings.Read(ModSettings.Change(text, type, all), type).Select(x => x.Value)));
    }

    [Fact]
    public void AValueThatCantBeRightIsRefused()
    {
        string No(int id, string value) => Assert.Throws<InvalidOperationException>(() => ModSettings.Change(Toml, ".toml", new() { [id] = value })).Message;
        Assert.Equal("radius has to be between 1 and 16.", No(0, "17"));
        Assert.Equal("radius has to be a whole number.", No(0, "4\nevil = 1"));
        Assert.Equal("speed has to be 0.5 or more.", No(1, "0.1"));
        Assert.Contains("LOW, HIGH", No(2, "MID"));
        Assert.Contains("one line", No(5, "a\nb"));
        Assert.Contains("isn't there", No(99, "1"));
    }

    [Fact]
    public void SavingKeepsTheVersionBeforeAndRefusesAChangedFile()
    {
        var s = Server("paper", ("plugins/Chairs/config.yml", "sit: true\n"), ("plugins/Chairs/lang/en.yml", "hi: hi\n"), ("plugins/Chairs/userdata/1.yml", "a: 1\n"), ("spigot.yml", "x: 1\n"), ("eula.txt", "eula=false"));
        Assert.Equal("Chairs plugins/Chairs/config.yml|The server itself spigot.yml", string.Join("|", ModSettings.List(s).Select(f => $"{f.Mod} {f.Path}")));
        var form = ModSettings.Open(s, "plugins/Chairs/config.yml");
        Assert.Equal(1, ModSettings.Save(s, form.Path, form.Stamp, new() { [0] = "false" }));
        var file = Path.Combine(s.Dir, "plugins", "Chairs", "config.yml");
        Assert.Equal("sit: false\n", File.ReadAllText(file));
        Assert.Contains("changed meanwhile", Assert.Throws<InvalidOperationException>(() => ModSettings.Save(s, form.Path, form.Stamp, new() { [0] = "true" })).Message);
        Assert.True(ModSettings.Open(s, form.Path).CanUndo);
        ModSettings.Undo(s, form.Path);
        Assert.Equal("sit: true\n", File.ReadAllText(file));
        ModSettings.Undo(s, form.Path);
        Assert.Equal("sit: false\n", File.ReadAllText(file));
        foreach (var bad in new[] { "../other/config.yml", "plugins/Chairs/lang/en.yml", "server.properties", file })
            Assert.Throws<InvalidOperationException>(() => ModSettings.Open(s, bad));
        File.WriteAllBytes(file, [(byte)'a', (byte)':', (byte)' ', 0xE9, (byte)'\n']);
        Assert.Contains("older way", Assert.Throws<InvalidOperationException>(() => ModSettings.Open(s, form.Path)).Message);
    }

    // ---------- Hangar ----------

    const string Versions = """
        {"pagination":{"count":3},"result":[
         {"name":"3.0-SNAPSHOT","channel":{"name":"Snapshot"},"downloads":{"PAPER":{"fileInfo":{"name":"a.jar","sizeBytes":5,"sha256Hash":"HASH"},"externalUrl":null,"downloadUrl":"https://hangarcdn.papermc.io/a.jar"}},"pluginDependencies":{},"platformDependencies":{"PAPER":["1.21.4"]}},
         {"name":"2.0","channel":{"name":"Release"},"downloads":{"PAPER":{"fileInfo":{"name":"../b.jar","sizeBytes":5,"sha256Hash":"HASH"},"externalUrl":null,"downloadUrl":"https://hangarcdn.papermc.io/b.jar"}},
          "pluginDependencies":{"PAPER":[{"name":"Vault","required":true,"externalUrl":null},{"name":"Maybe","required":false}]},"platformDependencies":{"PAPER":["1.21.3","1.21.4"]}},
         {"name":"1.0","channel":{"name":"Release"},"downloads":{"PAPER":{"fileInfo":null,"externalUrl":"https://example.org/x","downloadUrl":null}},"platformDependencies":{"PAPER":["1.20"]}}]}
        """;

    [Fact]
    public async Task HangarsAnswersFitWhatModrinthPluginsUse()
    {
        var answer = JsonNode.Parse(Versions.Replace("HASH", new string('a', 64)));
        var v = Hangar.Newest("Chairs", answer, "1.21.4")!;
        Assert.Equal("hangar:Chairs@2.0", (string?)v["id"]); // the release, not the newer snapshot
        Assert.Equal("b.jar", (string?)v["files"]![0]!["filename"]);
        Assert.Equal("hangar:Vault", string.Join(" ", ModUpdates.Needs(v)));
        Assert.Null(Hangar.Newest("Chairs", answer, "1.8"));
        // A file kept elsewhere has no fingerprint to check, so it isn't downloaded.
        var outside = Hangar.Newest("Chairs", answer, "1.20")!;
        Assert.Contains("maker's own site", (await Assert.ThrowsAsync<InvalidOperationException>(() => Hangar.InstallAsync(outside, _root))).Message);
        Assert.Equal("Chairs", Hangar.Slug("hangar:Chairs@2.0"));
        Assert.Throws<InvalidOperationException>(() => Hangar.Slug("hangar:../users"));
        var hits = Hangar.Hits(JsonNode.Parse("""{"result":[{"name":"Chairs","namespace":{"owner":"kim","slug":"Chairs"},"stats":{"downloads":12},"avatarUrl":"https://x/y.png","description":"Sit"},{"name":"odd"}]}"""));
        Assert.Equal("hangar:Chairs", (string?)hits["hits"]!.AsArray().Single()!["project_id"]);
    }

    // ---------- friends' mods ----------

    static string Jar(string path, string id)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open())) w.Write($$"""{"id":"{{id}}","name":"{{id}}","version":"1"}""");
        return Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    [Fact]
    public async Task TheFriendsPackHasTheModsTheServerHasNow()
    {
        var s = Server("fabric", ("config/a.txt", "x"));
        var mods = Path.Combine(s.Dir, "mods");
        var kept = Jar(Path.Combine(mods, "kept.jar"), "kept");
        var added = Jar(Path.Combine(mods, "added.jar"), "added");
        Jar(Path.Combine(mods, "own.jar"), "own");
        JsonObject File_(string path, string sha, string server) => new() { ["path"] = path, ["hashes"] = new JsonObject { ["sha1"] = sha, ["sha512"] = "x" }, ["env"] = new JsonObject { ["client"] = "required", ["server"] = server }, ["downloads"] = new JsonArray("https://x/" + path), ["fileSize"] = 1 };
        void Original(string mc)
        {
            File.Delete(Path.Combine(s.Dir, "modpack.mrpack"));
            using var zip = ZipFile.Open(Path.Combine(s.Dir, "modpack.mrpack"), ZipArchiveMode.Create);
            using (var w = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open()))
                w.Write(new JsonObject { ["files"] = new JsonArray(File_("mods/kept.jar", kept, "required"), File_("mods/gone.jar", new string('1', 40), "required"), File_("mods/shader.jar", new string('2', 40), "unsupported")), ["dependencies"] = new JsonObject { ["minecraft"] = mc } }.ToJsonString());
            using (var w = new StreamWriter(zip.CreateEntry("overrides/config/a.txt").Open())) w.Write("x");
            using (var w = new StreamWriter(zip.CreateEntry("overrides/mods/old.jar").Open())) w.Write("old");
        }
        var (facts, files) = (Mods.ModrinthFacts, Mods.PublishedFiles);
        try
        {
            Mods.ModrinthFacts = (_, _, _) => Task.FromResult(new JsonObject());
            Mods.PublishedFiles = (_, _) => Task.FromResult(new JsonObject { [added] = new JsonObject { ["files"] = new JsonArray(new JsonObject { ["url"] = "https://x/added.jar", ["hashes"] = new JsonObject { ["sha1"] = added, ["sha512"] = "y" } }) } });
            async Task<(string files, string entries)> Pack()
            {
                var dir = await Mods.FriendPackAsync(s, new Progress<string>());
                using var zip = ZipFile.OpenRead(Path.Combine(dir, $"{s.Id}.mrpack"));
                using var r = new StreamReader(zip.GetEntry("modrinth.index.json")!.Open());
                var index = JsonNode.Parse(r.ReadToEnd())!;
                Assert.Equal("1.21.4", (string?)index["dependencies"]!["minecraft"]);
                return (string.Join(" ", index["files"]!.AsArray().Select(f => (string?)f!["path"])), string.Join(" ", zip.Entries.Select(e => e.FullName).Skip(1)));
            }
            Original("1.21.4");
            Assert.Equal(("mods/kept.jar mods/shader.jar mods/added.jar", "overrides/config/a.txt overrides/mods/own.jar"), await Pack());
            Original("1.20.1"); // friends' own mods from another Minecraft version would stop their game
            Assert.Equal(("mods/kept.jar mods/added.jar", "overrides/config/a.txt overrides/mods/own.jar"), await Pack());
            File.Delete(Path.Combine(s.Dir, "modpack.mrpack"));
            Assert.Equal(("mods/added.jar", "overrides/mods/kept.jar overrides/mods/own.jar"), await Pack());
        }
        finally { (Mods.ModrinthFacts, Mods.PublishedFiles) = (facts, files); }
    }

    [Fact]
    public void FriendsModsStayCurrentThroughOneModAndACheckedAddress()
    {
        var s = Server("fabric", ("automodpack/server.toml", "# x\nrequire-automodpack = true # turns others away\n[secrets]\nvalidate = true\n"), ("automodpack/automodpack-server.json", "{\n  \"requireAutoModpackOnClient\": true,\n  \"other\": true\n}\n"));
        Assert.False(ModSync.On(s));
        Jar(Path.Combine(s.Dir, "mods", "automodpack.jar"), "automodpack");
        Assert.True(ModSync.On(s));
        Assert.True(ModSync.LetOthersIn(s));
        Assert.False(ModSync.LetOthersIn(s));
        Assert.Equal("# x\nrequire-automodpack = false # turns others away\n[secrets]\nvalidate = true\n", File.ReadAllText(Path.Combine(s.Dir, "automodpack", "server.toml")));
        Assert.Contains("\"requireAutoModpackOnClient\": false,\n  \"other\": true", File.ReadAllText(Path.Combine(s.Dir, "automodpack", "automodpack-server.json")));
        var pin = new string('b', 64);
        Assert.Equal(pin, ModSync.PinIn($"§aShare this: localhost#amp2={pin} (click to copy)"));
        Assert.Null(ModSync.PinIn("Unknown or incomplete command"));
        Assert.Null(ModSync.Address(s, "1.2.3.4:25570"));
        s.UpdateConfig(c => c.ModSyncPin = pin);
        Assert.Equal($"1.2.3.4:25570#amp2={pin}", ModSync.Address(s, "1.2.3.4:25570"));

        var f = new Invite.Facts("My server", "minecraft", "Minecraft", "tailscale", "1.2.3.4") { Mc = "1.21.4", Loader = "Fabric", NeedsMods = true, SyncAddress = $"1.2.3.4#amp2={pin}" };
        var steps = Invite.Steps(f);
        Assert.Contains("AutoModpack", steps[^2].Title);
        Assert.Equal(f.SyncAddress, steps[^1].Copy);
        Assert.DoesNotContain(".mrpack", Invite.Page(f));
        ModSync.Remove(s);
        Assert.Null(s.Config.ModSyncPin);
        Assert.False(ModSync.On(s));
    }

    [Fact]
    public async Task OnlyServersWithModsKeepFriendsModsCurrent()
    {
        Assert.False(ModSync.Fits(Server("paper")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ModSync.AddAsync(Server("vanilla"), new Progress<string>()));
    }
}

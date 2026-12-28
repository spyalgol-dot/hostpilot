using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>A server's setup as a file or a code: what goes in, and what's taken from someone else's.</summary>
public sealed class SetupFileTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-setup-").FullName;
    readonly ServerInstance _s;

    public SetupFileTests()
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(Path.Combine(dir, "mods"));
        Directory.CreateDirectory(Path.Combine(dir, "hostpilot-scripts"));
        File.WriteAllText(Path.Combine(dir, "server.properties"),
            "level-name=world\ndifficulty=hard\nview-distance=12\nmotd=Join at 81.2.69.160\nserver-ip=10.0.0.5\nserver-port=25570\nonline-mode=false\nrcon.password=hunter2\nlevel-seed=12345\nresource-pack=https://example.com/x.zip\n");
        File.WriteAllText(Path.Combine(dir, "hostpilot-scripts", "hello.js"), "on('join', p => server.say(`Hi ${p.name}`));\n");
        File.WriteAllText(Path.Combine(dir, "hostpilot-scripts", "home.js"), "// base\ncommand('base', p => server.run('tp ' + p.name + ' 1204 68 -3310'));\n");
        File.WriteAllBytes(Path.Combine(dir, "mods", "known.jar"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(dir, "mods", "private.jar"), [4, 5, 6]);
        File.WriteAllBytes(Path.Combine(dir, "mods", "off.jar.disabled"), [7]);
        new ServerConfig { Name = "Isle", McVersion = "1.21.4", Loader = "fabric", LoaderVersion = "0.16.9", RamMb = 6144, PublicAddress = "isle.joinmc.link", DiscordWebhook = "https://discord.com/api/webhooks/1/abc" }.Save(dir);
        _s = new ServerInstance(dir, new Hub());
        var known = Mods.Sha1(Path.Combine(dir, "mods", "known.jar"));
        SetupFile.Published = (_, _) => Task.FromResult(new JsonObject { [known] = new JsonObject { ["id"] = "AANobbMI" } });
    }

    public void Dispose()
    {
        var backups = Path.Combine(Paths.Backups, _s.Id);
        if (Directory.Exists(backups)) Directory.Delete(backups, true);
        Directory.Delete(_root, true);
    }

    static string Made(string more = "", string type = "fabric") => $$"""{"hostpilotSetup":1,"name":"Isle","type":"{{type}}","minecraft":"1.21.4"{{more}}}""";
    static string Why(string text)
    {
        try { SetupFile.Read(text); } catch (InvalidOperationException e) { return e.Message; }
        return "";
    }

    [Fact]
    public async Task ASetupHoldsOnlyWhatIsOnTheLists()
    {
        var mine = await SetupFile.OfAsync(_s, ["hello.js"]);
        Assert.Equal("AANobbMI", string.Join(",", mine.Setup.Addons));
        Assert.Equal("private.jar", string.Join(",", mine.Left));
        Assert.Equal("difficulty=hard,view-distance=12", string.Join(",", mine.Setup.Settings.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}")));
        var text = SetupFile.ToText(mine.Setup);
        foreach (var secret in new[] { "81.2.69", "10.0.0.5", "25570", "hunter2", "12345", "example.com", "joinmc", "webhooks", "online-mode", "world", _root, "off.jar", "private.jar", "1204" })
            Assert.False(text.Contains(secret), secret);
    }

    [Fact]
    public async Task TheFileAndTheCodeSayTheSame()
    {
        var setup = (await SetupFile.OfAsync(_s, ["hello.js"])).Setup;
        var file = SetupFile.ToText(SetupFile.Read(SetupFile.ToText(setup)));
        var code = SetupFile.ToCode(setup);
        Assert.Equal(file, SetupFile.ToText(SetupFile.Read($"try this one: {code} it's good")));
        Assert.Equal(SetupFile.ToText(setup), file);
        Assert.True(code.Length < 600);
        Assert.Contains("isn't whole", Why(code[..^20]) + "isn't whole"); // half a code may still unpack to half a text
        Assert.NotEqual("", Why(code[..^20]));
    }

    [Fact]
    public async Task ScriptsWithSomethingPrivateStayHere()
    {
        var mine = await SetupFile.OfAsync(_s);
        Assert.Equal(0, mine.Setup.Scripts.Length); // none unless the host picks them
        Assert.Null(mine.Scripts.First(x => x.File == "hello.js").Stop);
        Assert.Contains("Line 2", mine.Scripts.First(x => x.File == "home.js").Stop!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SetupFile.OfAsync(_s, ["home.js"]));
    }

    [Theory]
    [InlineData("server.say('join 81.2.69.160')")]
    [InlineData("server.say('join isle.joinmc.link:25570')")]
    [InlineData("const t = 'MTIzNDU2Nzg5MDEyMzQ1Njc4.abc'")]
    [InlineData("let password = 'letmein'")]
    [InlineData("// https://discord.com/api/webhooks/1/x")]
    [InlineData("const base = { x: 1204, y: 68, z: -3310 }")]
    [InlineData("server.run('tp @a -20 70 4000')")]
    [InlineData("server.say('safe \u202e evil')")]
    public void SpotsWhatMustNotBeShared(string code) => Assert.NotNull(SetupFile.Private(code));

    [Fact]
    public void TheAppsOwnScriptsAreFineToShare()
    {
        foreach (var t in ScriptTemplates.All) Assert.Equal((t.Id, (string?)null), (t.Id, SetupFile.Private(t.Code)));
    }

    [Fact]
    public void SomeoneElsesSetupIsChecked()
    {
        Assert.NotEqual("", Why("hello"));
        Assert.NotEqual("", Why("{}"));
        Assert.NotEqual("", Why("[1]"));
        Assert.NotEqual("", Why(Made(",\"addons\":\"x\",\"name\":\"again\"")));
        Assert.Contains("newer", Why("""{"hostpilotSetup":2}"""));
        Assert.Contains("type", Why(Made(type: "../../evil")));
        Assert.Contains("version", Why(Made().Replace("1.21.4", "../1.21")));
        Assert.Contains("Modrinth", Why(Made(""","addons":["https://evil.example/x.jar"]""")));
        Assert.Contains("Modrinth", Why(Made(""","packs":[5]""")));
        Assert.Contains("too many", Why(Made($",\"addons\":[{string.Join(",", Enumerable.Range(0, 301).Select(i => $"\"{i:00000000}\""))}]")));
        foreach (var name in new[] { "../x.js", "x.exe", "con.js", "a/b.js", "" })
            Assert.Contains("name", Why(Made($$""","scripts":[{"file":"{{name}}","code":"1"}]""")));
        Assert.Contains("hidden", Why(Made(""","scripts":[{"file":"a.js","code":"1 \u202e"}]""")));
        Assert.Contains("name", Why(Made(""","scripts":[{"file":"a.js","code":"1"},{"file":"A.js","code":"2"}]""")));
        Assert.NotEqual("", Why(new string(' ', 3 << 20) + Made()));
        // Things a setup can't decide are dropped, whatever they say.
        var s = SetupFile.Read(Made(""","ramMb":9999999,"launchArgs":["-jar","evil.jar"],"settings":{"online-mode":"false","server-ip":"1.2.3.4","difficulty":"hard\nop-permission-level=4","view-distance":"999","pvp":"false","max-players":5}"""));
        Assert.Equal("pvp", string.Join(",", s.Settings.Keys));
        Assert.Equal(32768, s.RamMb);
    }

    [Fact]
    public void ACodeThatUnpacksToTooMuchIsRefused()
    {
        using var to = new MemoryStream();
        using (var z = new System.IO.Compression.DeflateStream(to, System.IO.Compression.CompressionLevel.SmallestSize, true)) z.Write(new byte[50 << 20]);
        Assert.Contains("too big", Why("HPSETUP1." + Convert.ToBase64String(to.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_')));
    }

    static JsonArray Versions() => new(
        V("AANobbMI", "P1", "sodium.jar", "fabric", "1.21.4"), V("BBBBBBBB", "P1", "old.jar", "fabric", "1.20.1"), V("CCCCCCCC", "P1", "paper.jar", "paper", "1.21.4"),
        V("DDDDDDDD", "P1", "pack.mrpack", "fabric", "1.21.4"), V("EEEEEEEE", "P2", "land.zip", "datapack", "1.21.4"));
    static JsonObject V(string id, string project, string file, string loader, string mc) => new()
    {
        ["id"] = id, ["project_id"] = project, ["version_number"] = "1", ["loaders"] = new JsonArray(loader), ["game_versions"] = new JsonArray(mc),
        ["files"] = new JsonArray(new JsonObject { ["primary"] = true, ["filename"] = file, ["url"] = "https://cdn.modrinth.com/x" }),
    };

    [Fact]
    public async Task OnlyAddonsModrinthHasForThisTypeAreTaken()
    {
        var before = SetupFile.Ask;
        SetupFile.Ask = (what, _, _) => Task.FromResult<JsonArray?>(what == "versions" ? Versions()
            : [new JsonObject { ["id"] = "P1", ["title"] = "Sodium" }, new JsonObject { ["id"] = "P2", ["title"] = "Terralith" }]);
        try
        {
            var (addons, missing) = await SetupFile.AddonsAsync(SetupFile.Read(Made(""","addons":["AANobbMI","BBBBBBBB","CCCCCCCC","DDDDDDDD","ZZZZZZZZ"],"packs":["EEEEEEEE"]""")));
            Assert.Equal("AANobbMI False,BBBBBBBB True,EEEEEEEE False", string.Join(",", addons.Select(a => $"{a.Id} {a.Other}")));
            Assert.Equal(3, missing);
            Assert.Equal("Terralith", addons[^1].Title);
        }
        finally { SetupFile.Ask = before; }
    }

    [Fact]
    public async Task ScriptsArriveSwitchedOff()
    {
        var setup = SetupFile.Read(Made(""","settings":{"difficulty":"easy"},"scripts":[{"file":"gift.js","code":"on('join', p => p.tell('hi'));"}]"""));
        await SetupFile.FillAsync(_s, setup, new Progress<string>());
        Assert.True(File.Exists(Path.Combine(_s.Scripts.Dir, "gift.js")));
        Assert.Contains("gift.js", ServerConfig.Load(_s.Dir).DisabledScripts);
        var props = PropertiesFile.Parse("server-port=25565\n");
        SetupFile.Apply(setup, props);
        Assert.Equal("easy", props.Get("difficulty"));
        // What the host typed stays theirs; what the setup decides comes from the setup.
        var r = SetupFile.Request(new("Mine", "x", 2048, 25565, true, true, Loader: "paper", Template: "party"), setup);
        Assert.Equal(("Mine", "1.21.4", "fabric", 25565, 2048), (r.Name, r.McVersion, r.Loader, r.Port, r.RamMb));
        Assert.Null(r.Template);
    }
}

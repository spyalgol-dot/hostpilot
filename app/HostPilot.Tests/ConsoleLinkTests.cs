using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>The live player view on servers without the HostPilot Link mod: what the console says, and what is typed into it.</summary>
public sealed class ConsoleLinkTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-console-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    const string Steve = "11111111-2222-3333-4444-555555555555", Sam = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    ServerInstance Server(string mc = "1.21.8", string loader = "paper")
    {
        Json.Write(Path.Combine(_dir, "hostpilot.json"), new ServerConfig { Name = "T", McVersion = mc, Loader = loader });
        return new ServerInstance(_dir, new Hub());
    }

    /// <summary>Enough of a Minecraft console to carry items around: slots by the game's own names, answers in its own words.</summary>
    sealed class Game
    {
        public readonly Dictionary<string, Dictionary<string, string>> Slots = new() { ["Steve"] = [], ["Sam"] = [] };
        public readonly List<string> Sent = [];
        public string? Refuse;

        static readonly Regex Put = new(@"^item replace entity (\S+) (\S+) with (.+) (\d+)$"), Air = new(@"^item replace entity (\S+) (\S+) with minecraft:air$"),
            Copy = new(@"^item replace entity (\S+) (\S+) from entity (\S+) (\S+)$"), All = new(@"^execute as @a run data get entity @s (\S+)$"), One = new(@"^data get entity (\S+) (\S+)$");

        public Task<string> Ask(string command, CancellationToken ct)
        {
            Assert.True(Encoding.UTF8.GetByteCount(command) <= 1446, $"too long: {command.Length}");
            Sent.Add(command);
            return Task.FromResult(Answer(command.StartsWith("minecraft:") ? command[10..] : command));
        }

        string Answer(string c)
        {
            if (Refuse != null && c.StartsWith("item")) return Refuse;
            if (c == "list uuids") return $"There are 2 of a max of 20 players online: Steve ({Steve}), Sam ({Sam})";
            if (All.Match(c) is { Success: true } all) return string.Concat(Slots.Keys.Where(k => !k.StartsWith('@')).Select(n => $"{n} has the following entity data: {Data(n, all.Groups[1].Value)}"));
            if (One.Match(c) is { Success: true } one) return $"{one.Groups[1].Value} has the following entity data: {Data(one.Groups[1].Value, one.Groups[2].Value)}";
            if (c.StartsWith("execute at Steve run summon")) { Slots["@hand"] = []; return "Summoned new Armor Stand"; }
            if (c.StartsWith("kill @e")) { Slots.Remove("@hand"); return "Killed Armor Stand"; }
            if (c.StartsWith("data modify") || c.StartsWith("data remove")) return "Modified storage hostpilot:hand";
            if (Air.Match(c) is { Success: true } air) { Slots[Who(air.Groups[1].Value)].Remove(air.Groups[2].Value); return $"Replaced a slot on {air.Groups[1].Value} with [Air]"; }
            if (Put.Match(c) is { Success: true } put)
            {
                if (put.Groups[3].Value == "minecraft:air") Slots[Who(put.Groups[1].Value)].Remove(put.Groups[2].Value);
                else Slots[Who(put.Groups[1].Value)][put.Groups[2].Value] = $"id: \"{put.Groups[3].Value}\", count: {put.Groups[4].Value}";
                return $"Replaced a slot on {put.Groups[1].Value} with [Thing]";
            }
            if (Copy.Match(c) is { Success: true } copy)
            {
                var (to, from) = (Slots[Who(copy.Groups[1].Value)], Slots[Who(copy.Groups[3].Value)]);
                if (from.TryGetValue(copy.Groups[4].Value, out var it)) to[copy.Groups[2].Value] = it; else to.Remove(copy.Groups[2].Value);
                return "Replaced a slot on somebody with [Thing]";
            }
            if (c.StartsWith("tick query")) return "The game is running normallyTarget tick rate: 20.0 per second.\nAverage time per tick: 3.2ms (Target: 50.0ms)Percentiles: P50: 2.9ms";
            if (c.StartsWith("execute as @a run attribute")) return "Value of attribute Max Health for entity Steve is 20.0Value of attribute Max Health for entity Sam is 40.0";
            return "Gave 1 [Thing] to Steve";
        }

        static string Who(string s) => s.StartsWith("@e") ? "@hand" : s;

        string Data(string name, string path) => path switch
        {
            "Pos" => name == "Sam" ? "[100.5d, 70.0d, -30.25d]" : "[0.5d, 64.0d, 1.0E7d]",
            "Dimension" => "\"minecraft:the_nether\"", "Health" => "18.5f", "foodLevel" => "17", "foodSaturationLevel" => "2.5f", "XpLevel" => "30", "XpP" => "0.42857f",
            "playerGameType" => "1", "active_effects" => "[{duration: 200, id: \"minecraft:night_vision\", amplifier: 0b}]",
            "Inventory" => "[" + string.Join(", ", Slots[name].Where(s => s.Key.StartsWith("hotbar") || s.Key.StartsWith("inventory")).Select(s => $"{{Slot: {Number(s.Key)}b, {s.Value}}}")) + "]",
            "EnderItems" => "[" + string.Join(", ", Slots[name].Where(s => s.Key.StartsWith("ender")).Select(s => $"{{Slot: {s.Key.Split('.')[1]}b, {s.Value}}}")) + "]",
            "equipment" => "{" + string.Join(", ", Slots[name].Where(s => s.Key.StartsWith("armor") || s.Key == "weapon.offhand").Select(s => $"{s.Key.Split('.')[1]}: {{{s.Value}}}")) + "}",
            _ => "0",
        };
        static int Number(string slot) => int.Parse(slot.Split('.')[1]) + (slot.StartsWith("hotbar") ? 0 : 9);
    }

    [Fact]
    public async Task SeesEveryoneAndWhatTheyCarry()
    {
        var game = new Game();
        game.Slots["Steve"]["hotbar.0"] = "id: \"minecraft:diamond_sword\", count: 1, components: {\"minecraft:enchantments\": {\"minecraft:sharpness\": 5}, \"minecraft:damage\": 12}";
        game.Slots["Steve"]["inventory.3"] = "id: \"minecraft:dirt\", count: 64";
        game.Slots["Steve"]["armor.head"] = "id: \"minecraft:iron_helmet\", count: 1";
        game.Slots["Sam"]["enderchest.26"] = "id: \"minecraft:bread\", count: 3";
        var s = Server();
        var link = new ConsoleLink(s, new Hub(), game.Ask);
        await link.RoundAsync(0, true);

        Assert.Equal("Sam,Steve", string.Join(",", s.Players));
        var sam = link.Players[Sam].Info!;
        Assert.Equal((100.5, 70.0, "minecraft:the_nether", 18.5, 17), ((double)sam["x"]!, (double)sam["y"]!, (string)sam["dim"]!, (double)sam["health"]!, (int)sam["food"]!));
        Assert.Equal((30, "creative", 40.0, "Night Vision"), ((int)sam["xpLevel"]!, (string)sam["gamemode"]!, (double)sam["maxHealth"]!, (string)sam["effects"]![0]!));
        Assert.Equal(10_000_000d, (double)link.Players[Steve].Info!["z"]!);
        var inv = link.Players[Steve].Inv;
        Assert.Equal((1, 12, "Sharpness V"), ((int)inv["0"]!["count"]!, (int)inv["0"]!["damage"]!, (string)inv["0"]!["enchants"]![0]!));
        Assert.Equal(("minecraft:dirt", 64), ((string)inv["12"]!["id"]!, (int)inv["12"]!["count"]!));
        Assert.Equal("minecraft:iron_helmet", (string)inv["39"]!["id"]!);
        Assert.Equal(3, (int)link.Players[Sam].Ender["26"]!["count"]!);
        Assert.Equal((3.2, 20.0), (link.Mspt, link.Tps));
        Assert.All(game.Sent, c => Assert.StartsWith("minecraft:", c)); // plugins can't answer in Minecraft's place
    }

    static JsonObject Req(string op, params (string key, JsonNode? value)[] more)
    {
        var o = new JsonObject { ["op"] = op, ["uuid"] = Steve };
        foreach (var (k, v) in more) o[k] = v;
        return o;
    }

    [Fact]
    public async Task MovesAndSwapsWithoutLosingAnything()
    {
        var game = new Game();
        game.Slots["Steve"]["hotbar.0"] = "id: \"minecraft:dirt\", count: 5";
        game.Slots["Steve"]["armor.feet"] = "id: \"minecraft:iron_boots\", count: 1";
        var link = new ConsoleLink(Server(), new Hub(), game.Ask);
        await link.RoundAsync(0, true);

        await link.RequestAsync(Req("move", ("fromWhere", "inv"), ("from", 0), ("toWhere", "ender"), ("to", 2)));
        Assert.Equal((0, 5), (link.Players[Steve].Inv.Count(k => k.Key == "0"), (int)link.Players[Steve].Ender["2"]!["count"]!));

        await link.RequestAsync(Req("setSlot", ("where", "inv"), ("slot", 0), ("item", new JsonObject { ["id"] = "minecraft:golden_boots", ["count"] = 1 })));
        await link.RequestAsync(Req("move", ("fromWhere", "inv"), ("from", 0), ("toWhere", "inv"), ("to", 36)));
        var now = link.Players[Steve].Inv;
        Assert.Equal(("minecraft:golden_boots", "minecraft:iron_boots"), ((string)now["36"]!["id"]!, (string)now["0"]!["id"]!));
        Assert.DoesNotContain("@hand", game.Slots.Keys); // the helper is gone again
        await Assert.ThrowsAsync<InvalidOperationException>(() => link.RequestAsync(Req("move", ("fromWhere", "inv"), ("from", 5), ("toWhere", "inv"), ("to", 6))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => link.RequestAsync(Req("setSlot", ("where", "inv"), ("slot", 41), ("item", null))));

        game.Refuse = "The target does not have slot hotbar.0";
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => link.RequestAsync(Req("setSlot", ("where", "inv"), ("slot", 0), ("item", null))));
        Assert.Contains("does not have slot", e.Message);
    }

    [Fact]
    public async Task PutsASavedCopyBackSlotBySlot()
    {
        var game = new Game();
        game.Slots["Steve"]["hotbar.0"] = "id: \"minecraft:dirt\", count: 5";
        game.Slots["Steve"]["hotbar.1"] = "id: \"minecraft:stone\", count: 7";
        var link = new ConsoleLink(Server(), new Hub(), game.Ask);
        await link.RoundAsync(0, true);
        var saved = link.Players[Steve].Inv.DeepClone().AsObject();
        await link.RequestAsync(Req("setSlot", ("where", "inv"), ("slot", 0), ("item", null)));
        await link.RequestAsync(Req("setSlot", ("where", "inv"), ("slot", 30), ("item", new JsonObject { ["id"] = "minecraft:tnt", ["count"] = 2 })));

        var raw = new JsonObject();
        foreach (var (k, v) in saved) raw[k] = v!["raw"]!.DeepClone();
        game.Sent.Clear();
        await link.RequestAsync(Req("setAll", ("inv", raw), ("ender", new JsonObject())));
        Assert.Equal("0:5 1:7", string.Join(" ", link.Players[Steve].Inv.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value!["count"]}")));
        Assert.Equal(2, game.Sent.Count(c => c.Contains("item replace"))); // the stone was still there: not touched
    }

    [Fact]
    public async Task AFullShulkerBoxGoesOverInPieces()
    {
        var game = new Game();
        var link = new ConsoleLink(Server(), new Hub(), game.Ask);
        await link.RoundAsync(0, true);
        var items = string.Join(",", Enumerable.Range(0, 27).Select(i => $"{{slot:{i},item:{{id:\"minecraft:diamond_sword\",count:1,components:{{\"minecraft:custom_name\":\"Sword number {i} of the great collection\"}}}}}}"));
        await link.RequestAsync(Req("setSlot", ("where", "inv"), ("slot", 4), ("item", new JsonObject
        { ["id"] = "minecraft:shulker_box", ["count"] = 1, ["snbt"] = $"{{id:\"minecraft:shulker_box\",count:1,components:{{\"minecraft:container\":[{items}]}}}}" })));
        Assert.Equal(27, game.Sent.Count(c => c.Contains(" append value ")));
        Assert.Contains(game.Sent, c => c.Contains("equipment.mainhand set from storage hostpilot:hand item"));
        Assert.Contains(game.Sent, c => c.Contains("item replace entity Steve hotbar.4 from entity"));
        Assert.Contains(game.Sent, c => c.Contains("data remove storage hostpilot:hand"));
        Assert.DoesNotContain("@hand", game.Slots.Keys);
    }

    [Fact]
    public void ReadsHowFastEachKindOfServerRuns()
    {
        Assert.Equal((80.0, 12.5), Two(ConsoleLink.Tick("Target tick rate: 20.0 per second.\nAverage time per tick: 80.0ms (Target: 50.0ms)")));
        Assert.True((bool)ConsoleLink.Tick("The game is frozenTarget tick rate: 20.0 per second.\nAverage time per tick: 1.0ms (Target: 50.0ms)")!["frozen"]!);
        Assert.Equal((4.1, 19.9), Two(ConsoleLink.Paper("§6Server tick times §e(§7avg§e/§7min§e/§7max§e)§6 from last 5s§7,§6 10s§7,§6 1m§e:\n§6◴ §a4.1§7/§a2.0§7/§a9.9§e, §a4.0§7/§a2.0§7/§a9.9", "§6TPS from last 1m, 5m, 15m: §a19.9, §a20.0, §a*20.0")));
        Assert.Equal((2.5, 20.0), Two(ConsoleLink.Forge("Dim minecraft:overworld (dimension.minecraft.overworld): Mean tick time: 1.0 ms. Mean TPS: 20.000\nOverall: Mean tick time: 2.500 ms. Mean TPS: 20.000")));
        Assert.Equal((60.5, 16.5), Two(ConsoleLink.Forge("Overworld: 20.000 TPS (0.1 ms/tick)\nOverall: 16.529 TPS (60.5 ms/tick)")));
        Assert.Null(ConsoleLink.Tick("Unknown or incomplete command, see below for error"));
        Assert.Null(ConsoleLink.Paper("Unknown command", "Unknown command"));
        static (double, double) Two(JsonObject? p) => ((double)p!["mspt"]!, (double)p["tps"]!);
    }

    [Fact]
    public void AnswersGoToTheRightPlayer()
    {
        // "Al" is part of "Alice"; a player without the asked thing gives an error line; Steve wears a team prefix.
        var all = ConsoleLink.Answers("Alice has the following entity data: 5.0fAl has the following entity data: 6.0fFound no elements matching equipment\n[Red] Steve has the following entity data: \"a has the following entity data: b\"", ["Al", "Alice", "Steve"]);
        Assert.Equal((5.0, 6.0, "a has the following entity data: b"), (all["Alice"].AsNumber, all["Al"].AsNumber, all["Steve"].AsText));
    }

    [Theory]
    [InlineData("[12:00:01] [Server thread/INFO]: Steve was slain by Zombie", "death", null, "Zombie")]
    [InlineData("[12:00:01] [Server thread/INFO]: Steve was shot by Sam using [Bow of Doom]", "death", "Sam", null)]
    [InlineData("[12:00:01] [Server thread/INFO]: Steve fell from a high place", "death", null, null)]
    [InlineData("[12:00:01] [Server thread/INFO]: Bob fell from a high place", null, null, null)]
    [InlineData("[12:00:01] [Server thread/INFO]: <Sam> Steve was slain by Zombie", "chat", null, null)]
    [InlineData("[12:00:01] [Server thread/INFO]: Steve was kicked due to keepalive timeout!", null, null, null)]
    public void ReadsDeathsFromTheLog(string line, string? kind, string? killer, string? mob)
    {
        var e = PlayerLines.Read(line, ["Steve", "Sam"]);
        Assert.Equal((kind, killer, mob), ((string?)e?["kind"], (string?)e?["killer"], (string?)e?["mob"]));
    }

    [Fact]
    public void WhispersAndCommandsComeFromPapersLog()
    {
        var w = PlayerLines.Read("[12:00:01] [Server thread/INFO]: Steve issued server command: /msg Sam meet me at spawn")!;
        Assert.Equal(("whisper", "Sam", "meet me at spawn"), ((string)w["kind"]!, (string)w["to"]![0]!, (string)w["text"]!));
        Assert.Equal("home bed", (string)PlayerLines.Read("[12:00:01] [Server thread/INFO]: Steve issued server command: /home bed")!["text"]!);
    }

    [Fact]
    public void HidesItsOwnQuestionsOnly()
    {
        var link = new ConsoleLink(Server(), new Hub(), new Game().Ask);
        Assert.False(link.Mine("[12:00:01] [Server thread/INFO]: Rcon issued server command: /op Steve"));
        Assert.False(link.Mine("[12:00:01] [Server thread/INFO]: <Steve> Rcon issued server command: /list uuids"));
        Assert.False(link.Logged);
        Assert.True(link.Mine("[12:00:01] [Server thread/INFO]: Rcon issued server command: /minecraft:list uuids"));
        Assert.True(link.Logged);
    }

    [Fact]
    public void TheGuardTurnsAwayStrangersAndTakenNames()
    {
        var locks = new Dictionary<string, string> { ["steve"] = "u1" };
        string? Who(string ip) => ip switch { "100.64.0.1" => "u1", "100.64.0.2" => "u2", _ => null };
        string? Ask(string name, string ip, bool only = true) => JoinGuard.Refuse(name, ip, only, locks, Who);
        Assert.Null(Ask("Steve", "100.64.0.1"));
        Assert.Contains("belongs to someone else", Ask("Steve", "100.64.0.2")!);
        Assert.Contains("couldn't confirm", Ask("Steve", "100.64.0.9")!);
        Assert.Null(Ask("Sam", "100.64.0.9"));
        Assert.Null(Ask("Sam", "127.0.0.1"));
        Assert.Contains("only accepts players over Tailscale", Ask("Sam", "192.168.1.7")!);
        Assert.Null(Ask("Sam", "192.168.1.7", only: false));
        Assert.Equal("fd7a:115c:a1e0:0:0:0:0:1", LagReport.Addresses(["[12:00:01] [Server thread/INFO]: Sam[/[fd7a:115c:a1e0:0:0:0:0:1]:5000] logged in with entity id 5 at (0, 0, 0)"])["Sam"]);
    }

    // ---------- save files ----------

    string Save(ServerInstance s, string text)
    {
        var file = Path.Combine(s.WorldDir, "playerdata", Steve + ".dat");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, Nbt.Parse(text)!.ToFile());
        return file;
    }

    [Theory]
    [InlineData("1.21.8", "{Inventory:[{Slot:0b,id:\"minecraft:dirt\",count:5}],EnderItems:[],equipment:{head:{id:\"minecraft:iron_helmet\",count:1}},Health:20.0f,Pos:[0.5d,64.0d,0.5d]}")]
    [InlineData("1.19.2", "{Inventory:[{Slot:0b,id:\"minecraft:dirt\",Count:5b},{Slot:103b,id:\"minecraft:iron_helmet\",Count:1b}],EnderItems:[],Health:20.0f,Pos:[0.5d,64.0d,0.5d]}")]
    public void ChangesTheSaveFileOfSomeoneAway(string mc, string text)
    {
        var s = Server(mc);
        var file = Save(s, text);
        PlayerFile.Move(s, Steve, false, 0, true, 20);
        PlayerFile.Move(s, Steve, false, 39, false, 8);
        PlayerFile.Set(s, Steve, false, 40, new JsonObject { ["id"] = "minecraft:shield", ["count"] = 1 });
        var (inv, ender) = PlayerFile.Items(s, Steve)!.Value;
        Assert.Equal(("minecraft:iron_helmet", "minecraft:shield", 2, 5), ((string)inv["8"]!["id"]!, (string)inv["40"]!["id"]!, inv.Count, (int)ender["20"]!["count"]!));
        var saved = Nbt.ReadFile(file);
        Assert.Equal(Nbt.Kind.Float, saved["Health"]!.Type); // the rest is as it was
        Assert.True(File.Exists(file + "_old"));
        Assert.False(File.Exists(file + ".hostpilot"));
        Assert.Null(PlayerFile.Items(s, Sam));
        Assert.Throws<InvalidOperationException>(() => PlayerFile.Set(s, Sam, false, 0, null));
    }

    [Theory]
    [InlineData("{a:1b,b:[I;1,2],c:\"q\\\"x\",d:[1.5d,-2d],\"we ird\":{e:123456789012L}}")]
    [InlineData("[{id:\"minecraft:stone\"},{}]")]
    [InlineData("\"\"")]
    public void ReadsAndWritesGameData(string text) => Assert.Equal(text, Nbt.Parse(text)!.ToString());

    [Fact]
    public void DamagedGameDataIsRefused()
    {
        foreach (var bad in new[] { "{a:", "[1,2", "\"open", "{a}", "", "{a:1}}" }) Assert.Null(Nbt.Parse(bad));
        Assert.Null(Nbt.Parse(new string('[', 100_000)));
        var n = Nbt.Parse("{a:1b,l:[L;1L],s:\"é𝄞\\u0000\"}")!;
        var file = Path.Combine(_dir, "x.dat");
        File.WriteAllBytes(file, n.ToFile());
        Assert.Equal(n.ToString(), Nbt.ReadFile(file).ToString());
        File.WriteAllBytes(file, n.ToFile()[..20]);
        Assert.ThrowsAny<Exception>(() => Nbt.ReadFile(file));
    }
}

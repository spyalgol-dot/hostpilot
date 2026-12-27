using System.Runtime.InteropServices;
using System.Text;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Who broke it, land claims, ranks and leaderboards.</summary>
public sealed class CommunityTests : IDisposable
{
    const string Sam = "0f2c1f3a-9a3b-4c55-8d0e-1b2a3c4d5e6f", Kim = "7a1b2c3d-4e5f-4061-8273-8495a6b7c8d9";
    static readonly DateTime Now = new(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc);
    readonly string _root = Directory.CreateTempSubdirectory("hp-community-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    ServerInstance Server(string loader = "paper", string mc = "1.21.4")
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "server.properties"), "online-mode=true\nlevel-name=world\n");
        File.WriteAllText(Path.Combine(dir, "usercache.json"), $$"""[{"name":"Sam","uuid":"{{Sam}}"},{"name":"Kim","uuid":"{{Kim}}"}]""");
        new ServerConfig { Name = "Test", McVersion = mc, Loader = loader }.Save(dir);
        return new ServerInstance(dir, new Hub());
    }

    // ---------- a database file to read, as the add-ons make them ----------

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Open(byte[] file, out IntPtr db);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Exec(IntPtr db, byte[] sql, IntPtr a, IntPtr b, IntPtr c);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Close(IntPtr db);

    static void Database(string file, string sql)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var lib = NativeLibrary.Load(OperatingSystem.IsWindows() ? "winsqlite3" : "libsqlite3.so.0");
        T F<T>(string name) => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
        byte[] Z(string t) => [.. Encoding.UTF8.GetBytes(t), 0];
        Assert.Equal(0, F<Open>("sqlite3_open")(Z(file), out var db));
        Assert.Equal(0, F<Exec>("sqlite3_exec")(db, Z(sql), 0, 0, 0));
        Assert.Equal(0, F<Close>("sqlite3_close")(db));
    }

    static long At(double hoursAgo) => new DateTimeOffset(Now.AddHours(-hoursAgo)).ToUnixTimeSeconds();

    static void CoreProtect(ServerInstance s, string rows) => Database(Path.Combine(s.Dir, "plugins", "CoreProtect", "database.db"), $"""
        CREATE TABLE co_block (time INTEGER, user INTEGER, wid INTEGER, x INTEGER, y INTEGER, z INTEGER, type INTEGER, data INTEGER, meta BLOB, blockdata BLOB, action INTEGER, rolled_back INTEGER);
        CREATE TABLE co_container (time INTEGER, user INTEGER, wid INTEGER, x INTEGER, y INTEGER, z INTEGER, type INTEGER, data INTEGER, amount INTEGER, metadata BLOB, action INTEGER, rolled_back INTEGER);
        CREATE TABLE co_user (id INTEGER PRIMARY KEY, time INTEGER, user TEXT, uuid TEXT);
        CREATE TABLE co_world (id INTEGER, world TEXT);
        CREATE TABLE co_material_map (id INTEGER, material TEXT);
        CREATE TABLE co_entity_map (id INTEGER, entity TEXT);
        INSERT INTO co_user VALUES (1, 0, 'Sam', '{Sam}'), (2, 0, '#creeper', NULL), (3, 0, 'Kim', '{Kim}');
        INSERT INTO co_world VALUES (1, 'world'), (2, 'world_nether');
        INSERT INTO co_material_map VALUES (1, 'minecraft:oak_log'), (2, 'minecraft:diamond');
        INSERT INTO co_entity_map VALUES (1, 'cow');
        {rows}
        """);

    [Fact]
    public void ReadsWhoBrokeWhatFromCoreProtect()
    {
        var s = Server();
        Assert.Null(BlockHistory.Find(s));
        Assert.Empty(BlockHistory.Read(s, 24).People);
        CoreProtect(s, $"""
            INSERT INTO co_block VALUES ({At(30)}, 1, 1, 0, 64, 0, 1, 0, NULL, NULL, 0, 0);
            INSERT INTO co_block VALUES ({At(3)}, 1, 1, 10, 64, 10, 1, 0, NULL, NULL, 0, 0), ({At(3) + 5}, 1, 1, 11, 64, 10, 1, 0, NULL, NULL, 0, 0), ({At(3) + 9}, 1, 1, 12, 64, 10, 1, 0, NULL, NULL, 0, 0);
            INSERT INTO co_block VALUES ({At(2)}, 2, 1, 500, 70, 10, 1, 0, NULL, NULL, 0, 0), ({At(1.5)}, 1, 2, 5, 40, 5, 1, 0, NULL, NULL, 3, 0), ({At(1)}, 3, 1, 5, 40, 5, 1, 0, NULL, NULL, 1, 1);
            INSERT INTO co_container VALUES ({At(2.5)}, 1, 1, 13, 64, 10, 2, 0, 12, NULL, 0, 0);
            """);
        var page = BlockHistory.Read(s, 24, now: Now);
        Assert.False(page.More);
        Assert.Equal("Kim placed 1 oak log|Sam killed 1 cow|Creeper broke 1 oak log|Sam took 12 diamond|Sam broke 3 oak log",
            string.Join("|", page.Changes.Select(c => $"{c.Who} {c.Did} {c.Count} {c.What}")));
        Assert.True(page.Changes[0].Undone);
        Assert.Equal("the Nether", page.Changes[1].World);
        Assert.False(page.Changes[2].Player);
        var sam = page.People.First(p => p.Who == "Sam");
        Assert.Equal((3, 12, 1), (sam.Broke, sam.Took, sam.Killed));
        Assert.Equal("Creeper", page.People[^1].Who); // players first
        Assert.Equal(2, BlockHistory.Read(s, 24, "creeper", now: Now).Changes.Count + BlockHistory.Read(s, 1, now: Now).Changes.Count);
        Assert.Single(BlockHistory.Read(s, 24, most: 1, now: Now).Changes);
        Assert.True(BlockHistory.Read(s, 24, most: 1, now: Now).More);
    }

    [Fact]
    public void ReadsWhoBrokeWhatFromLedger()
    {
        var s = Server("fabric");
        string T(double hoursAgo) => Now.AddHours(-hoursAgo).ToString("yyyy-MM-dd HH:mm:ss.fff");
        Database(Path.Combine(s.WorldDir, "ledger.sqlite"), $"""
            CREATE TABLE ActionIdentifiers (id INTEGER PRIMARY KEY, action_identifier TEXT);
            CREATE TABLE ObjectIdentifiers (id INTEGER PRIMARY KEY, identifier TEXT);
            CREATE TABLE players (id INTEGER PRIMARY KEY, player_id BLOB, player_name TEXT);
            CREATE TABLE sources (id INTEGER PRIMARY KEY, name TEXT);
            CREATE TABLE worlds (id INTEGER PRIMARY KEY, identifier TEXT);
            CREATE TABLE actions (id INTEGER PRIMARY KEY AUTOINCREMENT, action_id INTEGER, time TEXT, x INTEGER, y INTEGER, z INTEGER, world_id INTEGER, object_id INTEGER, old_object_id INTEGER, block_state TEXT, old_block_state TEXT, source INTEGER, player_id INTEGER, extra_data TEXT, rolled_back BOOLEAN);
            INSERT INTO ActionIdentifiers VALUES (1, 'block-break'), (2, 'block-place'), (3, 'item-remove'), (4, 'something-new');
            INSERT INTO ObjectIdentifiers VALUES (1, 'minecraft:air'), (2, 'minecraft:stone'), (3, 'minecraft:emerald');
            INSERT INTO players VALUES (1, NULL, 'Sam');
            INSERT INTO sources VALUES (1, 'player'), (2, 'explosion');
            INSERT INTO worlds VALUES (1, 'minecraft:overworld'), (2, 'minecraft:the_end');
            INSERT INTO actions (action_id, time, x, y, z, world_id, object_id, old_object_id, source, player_id, rolled_back) VALUES
              (1, '{T(50)}', 1, 1, 1, 1, 1, 2, 1, 1, 0), (1, '{T(5)}', 1, 1, 1, 1, 1, 2, 1, 1, 0), (4, '{T(4)}', 1, 1, 1, 1, 1, 2, 1, 1, 0),
              (3, '{T(3)}', 1, 1, 1, 2, 3, 3, 1, 1, 0), (1, '{T(2)}', 9, 9, 9, 1, 1, 2, 2, NULL, 0);
            """);
        var page = BlockHistory.Read(s, 24, now: Now);
        Assert.Equal("Explosion broke 1 stone|Sam took 1 emerald|Sam broke 1 stone", string.Join("|", page.Changes.Select(c => $"{c.Who} {c.Did} {c.Count} {c.What}")));
        Assert.Equal("the End", page.Changes[1].World);
        Assert.Equal(Now.AddHours(-2), page.Changes[0].At);
    }

    [Theory]
    [InlineData(false, "Sam", true, 24, false, "co rollback u:Sam t:24h r:#global")]
    [InlineData(false, "#creeper", false, 1, true, "co restore u:#creeper t:1h r:#global")]
    [InlineData(true, "Sam", true, 72, false, "ledger rollback source:Sam after:72h range:@global")]
    [InlineData(true, "explosion", false, 3, true, "ledger restore source:@explosion after:3h range:@global")]
    public void UndoesThroughTheAddonsCommand(bool ledger, string source, bool player, int hours, bool restore, string command) =>
        Assert.Equal(command, BlockHistory.Command(ledger, source, player, hours, restore));

    [Theory]
    [InlineData("Sam t:900d", 24)]
    [InlineData("Sam\nop Sam", 24)]
    [InlineData("", 24)]
    [InlineData("Sam", 25)]
    public void NothingElseGetsIntoTheUndoCommand(string source, int hours) =>
        Assert.Throws<InvalidOperationException>(() => BlockHistory.Command(false, source, true, hours, false));

    [Fact]
    public async Task UndoNeedsAHistoryAndARunningServer()
    {
        var s = Server();
        Assert.Contains("no history yet", (await Assert.ThrowsAsync<InvalidOperationException>(() => BlockHistory.UndoAsync(s, "Sam", 24, false, false, new Progress<string>()))).Message);
        CoreProtect(s, "");
        Assert.Contains("Start the server", (await Assert.ThrowsAsync<InvalidOperationException>(() => BlockHistory.UndoAsync(s, "Sam", 24, false, false, new Progress<string>()))).Message);
    }

    // ---------- leaderboards ----------

    static void Stats(ServerInstance s, string uuid, long ticks, int stone, int deaths) => File.WriteAllText(
        Path.Combine(Directory.CreateDirectory(Path.Combine(s.WorldDir, "stats")).FullName, uuid + ".json"),
        $$$"""{"stats":{"minecraft:custom":{"minecraft:play_time":{{{ticks}}},"minecraft:deaths":{{{deaths}}}},"minecraft:mined":{"minecraft:stone":{{{stone}}},"minecraft:dirt":5}},"DataVersion":4189}""");

    static void Older(ServerInstance s) // files written in the same second look unchanged
    {
        foreach (var f in Directory.GetFiles(Path.Combine(s.WorldDir, "stats"))) File.SetLastWriteTimeUtc(f, File.GetLastWriteTimeUtc(f).AddMinutes(-5));
    }

    static string Show(IEnumerable<Leaderboards.Place> places) => string.Join(", ", places.Select(p => $"{p.Name} {p.Text}"));

    [Fact]
    public void CountsEverythingAndThisWeek()
    {
        var s = Server();
        Stats(s, Sam, 72_000 * 10, 100, 0);
        Stats(s, Kim, 72_000 / 2, 2000, 3);
        Older(s);
        var monday = new DateTime(2026, 12, 21, 9, 0, 0);
        var t = Leaderboards.Read(s, monday).ToDictionary(x => x.Id);
        Assert.Equal("Sam 10 h, Kim 0.5 h", Show(t["time"].Ever));
        Assert.Equal("Kim 2,005, Sam 105", Show(t["mined"].Ever));
        Assert.Equal("Kim 3", Show(t["deaths"].Ever)); // nobody's listed with nothing
        Assert.Empty(t["time"].Week);
        Assert.Null(t["time"].LastWeek);

        Stats(s, Kim, 72_000 * 4, 2010, 3);
        t = Leaderboards.Read(s, monday.AddDays(6)).ToDictionary(x => x.Id);
        Assert.Equal("Kim 3.5 h", Show(t["time"].Week));
        Assert.Equal("Kim 10", Show(t["mined"].Week));

        t = Leaderboards.Read(s, monday.AddDays(7)).ToDictionary(x => x.Id);
        Assert.Empty(t["time"].Week);
        Assert.Equal("Kim 3.5 h", Show([t["time"].LastWeek!]));

        // A new world starts every count again: that's not less than nothing.
        Older(s);
        Stats(s, Kim, 72_000, 1, 0);
        Assert.Equal("Kim 1 h", Show(Leaderboards.Read(s, monday.AddDays(8)).First(x => x.Id == "time").Week));
    }

    [Fact]
    public void WeeksStartOnMonday()
    {
        Assert.Equal("2026-12-21", Leaderboards.MondayOf(new(2026, 12, 21)));
        Assert.Equal("2026-12-21", Leaderboards.MondayOf(new(2026, 12, 27, 23, 59, 0)));
        Assert.Equal("2026-12-28", Leaderboards.MondayOf(new(2027, 1, 1)));
        Assert.Empty(Leaderboards.Read(Server(mc: "1.12.2")));
    }

    [Fact]
    public void ShowsABoardInTheGame()
    {
        var b = Leaderboards.Get("time");
        List<Leaderboards.Place> places = [new("Sam", Sam, 72_000 * 10 + 5, "10 h")];
        var first = Leaderboards.Commands(b, true, places, null, []);
        Assert.Equal("scoreboard objectives remove hp_board", first[0]);
        Assert.Equal("""scoreboard objectives add hp_board dummy {"text":"Time played this week (hours)","color":"gold"}""", first[1]);
        Assert.Equal("scoreboard players set Sam hp_board 10", first[^1]);
        // Later only the numbers change, and who fell off goes.
        Assert.Equal(["scoreboard players reset Kim hp_board", "scoreboard players set Sam hp_board 10"], Leaderboards.Commands(b, true, places, "time week", ["Sam", "Kim"]));
        Assert.Equal(["scoreboard objectives remove hp_board"], Leaderboards.Commands(null, false, [], "on", []));
        Assert.Empty(Leaderboards.Commands(null, false, [], null, []));
    }

    // ---------- ranks ----------

    static Rank Vip(string id = "aaaaaa") => new() { Id = id, Name = "VIP", Color = "gold", Players = ["Sam"], Powers = ["time"] };

    [Fact]
    public void ChecksWhatWasTyped()
    {
        var ok = Ranks.Check([new Rank { Name = " VIP ", Players = [" Sam ", "", ".Kim_K"], Powers = ["time", "everything"] }]);
        Assert.Equal(("VIP", "Sam,.Kim_K", "time"), (ok[0].Name, string.Join(",", ok[0].Players), string.Join(",", ok[0].Powers)));
        Assert.Matches("^[0-9a-f]{6}$", ok[0].Id);
        Assert.Equal(ok[0].Id, Ranks.Check(ok)[0].Id);
        void No(params Rank[] ranks) => Assert.Throws<InvalidOperationException>(() => Ranks.Check([.. ranks]));
        No(new Rank { Name = "" });
        No(new Rank { Name = "VIP\nop Sam" });
        No(new Rank { Name = "VIP" }, new Rank { Name = "vip" });
        No(new Rank { Name = "A", Color = "gold\n" });
        No(new Rank { Name = "A", Players = ["@a"] });
        No(new Rank { Name = "A", Players = ["Sam"] }, new Rank { Name = "B", Players = ["sam"] });
        No(new Rank { Name = "A", AfterHours = -1 });
        Assert.Empty(Ranks.Check(null));
    }

    [Fact]
    public void PlayTimeEarnsARank()
    {
        List<Rank> ranks = [new() { Id = "aaaaaa", Name = "Regular", AfterHours = 5 }, new() { Id = "bbbbbb", Name = "Veteran", AfterHours = 50 }, Vip("cccccc")];
        var who = Ranks.Who(ranks, [("Sam", 100), ("Kim", 60), ("Lee", 5), ("New", 4.9), ("?", 90)]);
        Assert.Equal("Kim Veteran,Lee Regular,Sam VIP", string.Join(",", who.OrderBy(w => w.Key).Select(w => $"{w.Key} {w.Value.Name}")));
    }

    [Fact]
    public void TellsTheGameWhatChangedAndNothingElse()
    {
        var ranks = new List<Rank> { Vip() };
        var who = Ranks.Who(ranks, []);
        string? Uuid(string n) => n == "Sam" ? Sam : null;
        var (look, seen) = Ranks.Commands(ranks, who, new(), false, Uuid);
        Assert.Contains("""team modify hp_aaaaaa prefix {"text":"[VIP] ","color":"gold"}""", look);
        Assert.Equal("team join hp_aaaaaa Sam", look[^1]);
        Assert.DoesNotContain(look, c => c.StartsWith("lp ") || c.StartsWith("op "));

        var (all, done) = Ranks.Commands(ranks, who, seen, true, Uuid);
        Assert.Contains("lp group hp_aaaaaa permission set minecraft.command.time true", all);
        Assert.Contains("lp group hp_aaaaaa permission unset minecraft.command.ban", all);
        Assert.Contains($"lp user {Sam} parent add hp_aaaaaa", all);

        // The rank is deleted: the team, the person's powers and the group go.
        var (undo, after) = Ranks.Commands([], [], done, true, Uuid);
        Assert.Equal(["team remove hp_aaaaaa", $"lp user {Sam} parent remove hp_aaaaaa", "lp deletegroup hp_aaaaaa"], undo);
        Assert.Empty(Ranks.Commands([], [], after, true, Uuid).commands);

        // Deleted while the powers add-on is off: it's still done once it's back.
        var (_, waiting) = Ranks.Commands([], [], done, false, Uuid);
        Assert.Contains("lp deletegroup hp_aaaaaa", Ranks.Commands([], [], waiting, true, Uuid).commands);
    }

    [Fact]
    public void AnAddonIsOnlyOnWhenEveryPartIs()
    {
        var s = Server("vanilla");
        Assert.All(Community.StatusOf(s), a => Assert.False(a.Fits || a.On));
        Assert.All(Community.StatusOf(Server("fabric")), a => Assert.True(a.Fits && !a.On));
        Assert.False(Community.StatusOf(Server("neoforge")).First(a => a.Id == "history").Fits);
    }

    [LiveFact]
    public async Task EveryCommunityAddonCanBeDownloaded()
    {
        foreach (var a in Community.All)
            foreach (var (loader, slugs) in a.Slugs)
                foreach (var slug in slugs)
                    Assert.True((await Modrinth.GameVersionsAsync(slug, ServerTypes.Get(loader).ModrinthLoaders)).Count > 0, $"{slug} on {loader}");
    }
}

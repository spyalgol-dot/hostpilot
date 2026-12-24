using HostPilot.Core;
using Friend = HostPilot.Core.LagReport.Friend;

namespace HostPilot.Tests;

/// <summary>"Why is it laggy?": the blame goes to the right side (server, PC, one friend), with a fix that fits.</summary>
public sealed class LagReportTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-lag-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static readonly LagReport.Facts Fine = new() { Running = true, Tps = 20, ServerCpu = 10, PcCpu = 30, FreeMb = 8000 };
    static readonly Checkup.Finding View = new("view", "bad", "View distance is 32 chunks", "Heavy.", "Set to 10"), Sim = new("sim", "warn", "Simulation distance is 10 chunks", "Heavy.", "Set to 6");

    static string Ids(LagReport.Report r) => string.Join(" ", r.Causes.Select(c => c.Id));

    [Fact]
    public void AllWellSaysSoAndBlamesNobody()
    {
        // Heavy settings that aren't causing lag belong to the performance check, not here.
        var r = LagReport.Explain(Fine with { Settings = [View], CanAddMods = true, Friends = [new("Sam", "100.64.0.2", 40, false)] });
        Assert.Equal(("good", "No lag right now", ""), (r.Level, r.Headline, Ids(r)));
        Assert.Contains("everyone's connection is quick", r.Text);
        Assert.Equal("off", LagReport.Explain(new()).Level);
        // Paper and friends can't say how fast the world runs: don't claim it does.
        Assert.DoesNotContain("full speed", LagReport.Explain(Fine with { Tps = null }).Text);
        // One short hiccup is someone joining.
        Assert.Equal("good", LagReport.Explain(Fine with { Hiccups = [2100] }).Level);
    }

    [Fact]
    public void ASlowServerNamesTheLikeliestReasonFirst()
    {
        var r = LagReport.Explain(Fine with { Tps = 12, PcCpu = 97, ServerCpu = 20, FreeMb = 400, Settings = [View, Sim], CanAddMods = true });
        Assert.Equal("bad", r.Level);
        Assert.Contains("60% of normal speed", r.Text);
        Assert.Equal("memory busy settings mods explore world", Ids(r));
        Assert.Equal(new LagReport.Fix("settings", "Fix them"), r.Causes[2].Fix);
        Assert.Equal("Set to 10", LagReport.Explain(Fine with { Tps = 12, Settings = [View] }).Causes[0].Fix!.Label);
        // The PC is busy because of the server itself: nothing else to close.
        Assert.DoesNotContain("busy", Ids(LagReport.Explain(Fine with { Tps = 12, PcCpu = 97, ServerCpu = 80 })));
        Assert.Equal("warn", LagReport.Explain(Fine with { Tps = 18 }).Level);
    }

    [Fact]
    public void ChangedTickRatesArentLag()
    {
        Assert.Equal("good", LagReport.Explain(Fine with { Tps = 10, Target = 10 }).Level);
        Assert.Equal("good", LagReport.Explain(Fine with { Tps = 0, OnPurpose = "Paused." }).Level);
        var stuck = LagReport.Explain(Fine with { Tps = 0, StalledMs = 12_400 });
        Assert.Equal(("bad", "The server is stuck"), (stuck.Level, stuck.Headline));
        Assert.Contains("12 seconds", stuck.Text);
    }

    [Fact]
    public void ConnectionsAreBlamedOnlyWhenTheServerKeepsUp()
    {
        Friend sam = new("Sam", "100.64.0.2", 240, false), kim = new("Kim", "100.64.0.3", 30, false), me = new("Host", "127.0.0.1", 0, false);
        var one = LagReport.Explain(Fine with { Friends = [sam, kim, me] });
        Assert.Equal(("warn", "ping:Sam"), (one.Level, Ids(one)));
        Assert.Equal("The server is fine. Sam's connection is slow", one.Headline);
        // Everyone at once: it's this end.
        var all = LagReport.Explain(Fine with { Friends = [sam, kim with { Ping = 300 }, me] });
        Assert.Equal(("Your internet looks busy", "upload"), (all.Headline, Ids(all)));
        // A slow server answers late, so high pings say nothing about the friend.
        Assert.DoesNotContain("ping:", Ids(LagReport.Explain(Fine with { Tps = 9, Friends = [sam] })));
    }

    [Fact]
    public void RelayedFriendsGetADirectPathOffered()
    {
        var r = LagReport.Explain(Fine with { Friends = [new("Sam", "100.64.0.2", 180, true, "jnb")] });
        Assert.Equal("relay:Sam relay", Ids(r));
        Assert.Equal(new LagReport.Fix("direct", "Connect directly", "100.64.0.2"), r.Causes[0].Fix);
        Assert.Equal("warn", r.Level);
        // Quick anyway: leave it. Not measured (Paper): mention it, don't raise the alarm.
        Assert.Equal("", Ids(LagReport.Explain(Fine with { Friends = [new("Sam", "100.64.0.2", 45, true, "jnb")] })));
        Assert.Equal("good", LagReport.Explain(Fine with { Tps = null, Friends = [new("Sam", "100.64.0.2", null, true, "jnb")] }).Level);
    }

    [Fact]
    public void ReadsHiccupsFromEveryKindOfServerLog()
    {
        const string Tail = "Can't keep up! Is the server overloaded? Running 2500ms or 50 ticks behind";
        List<string> log =
        [
            "[11:40:00] [Server thread/WARN]: " + Tail,           // before this start
            "[11:50:00] [Server thread/INFO]: Done (12.3s)! For help, type \"help\"",
            "[11:50:20] [Server thread/WARN]: " + Tail,           // still settling in
            "[11:52:00] [Server thread/WARN]: " + Tail,           // too long ago
            "[12:01:00] [Server thread/WARN]: " + Tail,           // Fabric, Vanilla
            "[12:02:00 WARN]: " + Tail.Replace("2500", "6100"),   // Paper
            "[24Dec2026 12:03:00.123] [Server thread/WARN] [minecraft/MinecraftServer]: " + Tail, // Forge
            "[12:04:00] [Server thread/INFO]: <Sam> ]: " + Tail,  // someone typing it
        ];
        Assert.Equal([2500, 6100, 2500], LagReport.Hiccups(log, new TimeSpan(12, 5, 0)));
        var r = LagReport.Explain(Fine with { Tps = null, Hiccups = [2500, 6100, 2500] });
        Assert.Equal("The server froze 3 times in the last 10 minutes", r.Headline);
        Assert.Contains("6.1 seconds", r.Text);
        // Past midnight.
        Assert.Equal([2500], LagReport.Hiccups(["[23:58:00] [Server thread/WARN]: " + Tail], new TimeSpan(0, 3, 0)));
    }

    [Fact]
    public void KnowsWhoJoinedFromWhere()
    {
        var ips = LagReport.Addresses([
            "[12:00:00 INFO]: Sam[/100.64.0.2:51234] logged in with entity id 12 at ([world]1.0, 64.0, 2.0)",
            "[12:00:01] [Server thread/INFO]: <Kim> ]: Sam[/6.6.6.6:1] logged in with entity id 1",
            "[12:09:00] [Server thread/INFO]: Kim[/100.64.0.3:5] logged in with entity id 13 at (1, 2, 3)"]);
        Assert.Equal(("100.64.0.2", "100.64.0.3", 2), (ips["Sam"], ips["Kim"], ips.Count));
    }

    [Fact]
    public void OffersSpeedUpModsOnlyWhereTheyFitAndAreMissing()
    {
        var s = new ServerInstance(_dir, new Hub());
        s.UpdateConfig(c => { c.Loader = "fabric"; c.McVersion = "1.21.4"; });
        Assert.Equal(["lithium", "ferrite-core"], Optimizer.Missing(s));
        Directory.CreateDirectory(Path.Combine(_dir, "mods"));
        File.WriteAllText(Path.Combine(_dir, "mods", "Lithium-fabric-0.15.jar"), "");
        File.WriteAllText(Path.Combine(_dir, "mods", "ferritecore-7.1-fabric.jar"), "");
        Assert.Empty(Optimizer.Missing(s));
        s.UpdateConfig(c => c.Loader = "paper");
        Assert.Empty(Optimizer.Missing(s));
    }

    [Fact]
    public void MeasuresHowBusyThePcIs()
    {
        Assert.Equal(75, SystemInfo.CpuPercent(idle: 25, total: 100));
        Assert.Equal(0, SystemInfo.CpuPercent(idle: 101, total: 100)); // clocks can disagree by a hair
    }
}

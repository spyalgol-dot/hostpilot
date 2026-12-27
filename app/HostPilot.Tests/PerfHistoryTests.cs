using System.Text.Json.Nodes;
using HostPilot.Core;
using Xunit;

namespace HostPilot.Tests;

public class PerfHistoryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hp-perf-" + Guid.NewGuid().ToString("n"));
    static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    static PerfHistory.Look Look(double cpu = 10, int players = 0, double? tps = 20, double? mspt = 5) => new(cpu, 2048, players, tps, mspt);
    string[] Files() => Directory.GetFiles(Path.Combine(_dir, ".hostpilot", "performance")).Select(f => Path.GetFileName(f)!).Order().ToArray();

    [Fact]
    public void AMinuteIsAveragedAndSurvivesARestart()
    {
        var h = new PerfHistory(_dir);
        h.Add(Look(10, 1, 20), Noon);
        h.Add(Look(30, 3, 10), Noon.AddSeconds(20));
        h.Flush();
        var (step, points, sum) = new PerfHistory(_dir).Read(1, Noon.AddMinutes(1), TimeZoneInfo.Utc);
        Assert.Equal(1, step);
        var p = Assert.Single(points);
        Assert.Equal((Noon.ToUnixTimeMilliseconds(), 20.0, 30.0, 3, 15.0, 10.0), (p.T, p.Cpu, p.CpuMax, p.Players, p.Tps!.Value, p.TpsMin!.Value));
        Assert.Equal((1, 1, 3, 12), (sum.OnMinutes, sum.SlowMinutes, sum.MostPlayers, sum.BusiestHour!.Value));
    }

    [Fact]
    public void TheMinuteUnderWayCountsAndTimeOffIsAGap()
    {
        var h = new PerfHistory(_dir);
        h.Add(Look(), Noon);
        h.Add(Look(), Noon.AddMinutes(30));
        var (_, points, sum) = h.Read(1, Noon.AddMinutes(30), TimeZoneInfo.Utc);
        Assert.Equal(new[] { Noon.ToUnixTimeMilliseconds(), Noon.AddMinutes(30).ToUnixTimeMilliseconds() }, points.Select(p => p.T).ToArray());
        Assert.Equal(2, sum.OnMinutes);
    }

    [Fact]
    public void AWeekFitsInAFewPointsAndSpansDays()
    {
        var h = new PerfHistory(_dir);
        for (var m = 0; m < 3 * 1440; m += 5) h.Add(Look(players: m == 1500 ? 7 : 1), Noon.AddMinutes(m));
        var end = Noon.AddDays(3);
        var (step, points, sum) = h.Read(7 * 24, end, TimeZoneInfo.Utc);
        Assert.Equal(56, step);
        Assert.InRange(points.Count, 70, 85);
        Assert.True(points.Zip(points.Skip(1)).All(x => x.First.T < x.Second.T));
        Assert.Equal((7, Noon.AddMinutes(1500).ToUnixTimeMilliseconds()), (sum.MostPlayers, sum.MostPlayersAt!.Value));
        Assert.Equal(4, Files().Length);
        Assert.Equal(24 * 60 / 5 - 1, h.Read(24, end, TimeZoneInfo.Utc).summary.OnMinutes);
    }

    [Fact]
    public void OldDaysGoAndDamagedLinesAreSkipped()
    {
        var h = new PerfHistory(_dir);
        h.Add(Look(), Noon);
        h.Flush();
        var file = Path.Combine(_dir, ".hostpilot", "performance", Files()[0]);
        File.AppendAllText(file, "29,1\nhello\n,,,,,,,,,\n");
        Assert.Single(h.Read(1, Noon, TimeZoneInfo.Utc).points);
        h.Add(Look(), Noon.AddDays(PerfHistory.KeepDays + 2));
        h.Flush();
        Assert.Equal(new[] { "2027-01-26.csv" }, Files());
    }

    [Fact]
    public void NothingYetIsEmptyNotAnError()
    {
        var (_, points, sum) = new PerfHistory(_dir).Read(24, Noon);
        Assert.Empty(points);
        Assert.Equal((0, 0), (sum.OnMinutes, sum.MostPlayers));
        Assert.Null(sum.BusiestHour);
    }

    [Theory]
    [InlineData("""{"tps":10,"mspt":5,"target":10}""", 20.0)]
    [InlineData("""{"tps":15,"mspt":66,"target":20}""", 15.0)]
    [InlineData("""{"tps":5000,"mspt":1,"target":20,"sprinting":true}""", null)]
    [InlineData("""{"tps":0,"mspt":0,"target":20,"paused":true}""", null)]
    [InlineData("""{"tps":20,"mspt":5,"target":20,"stalledMs":9000}""", 0.0)]
    [InlineData("null", null)]
    public void TicksAreJudgedAgainstTheRateTheyAreSetTo(string perf, double? tps) =>
        Assert.Equal(tps, PerfHistory.From(1, 1, 1, Json.ParseOrNull(perf) as JsonObject).Tps);
}

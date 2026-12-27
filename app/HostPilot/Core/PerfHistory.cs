using System.Globalization;

namespace HostPilot.Core;

/// <summary>
/// How a server did over days: one line a minute in .hostpilot/performance/{day}.csv, about 60 KB for a full day, kept
/// for <see cref="KeepDays"/> days. Minutes the server was off have no line, so they show as gaps and not as zero.
/// </summary>
public sealed class PerfHistory(string serverDir)
{
    public const int KeepDays = 35;

    /// <summary>One look at the server. Tps is out of 20 whatever the tick rate is set to, and null while the world is paused on purpose.</summary>
    public sealed record Look(double Cpu, double RamMb, int Players, double? Tps = null, double? Mspt = null);

    /// <summary>A stretch of time in a chart; Cpu, Ram, Tps and Mspt are averages, the rest are the worst or most in it.</summary>
    public sealed record Point(long T, double Cpu, double CpuMax, double Ram, double RamMax, int Players, double? Tps, double? TpsMin, double? Mspt, double? MsptMax);

    public sealed record Summary(int OnMinutes, int SlowMinutes, int MostPlayers, long? MostPlayersAt, int? BusiestHour, double CpuMax, double RamMax);

    sealed class Sum
    {
        public int N, TickN, Players;
        public double Cpu, CpuMax, Ram, RamMax, Tps, TpsMin = double.MaxValue, Mspt, MsptMax;

        public void Add(Look l)
        {
            N++; Cpu += l.Cpu; Ram += l.RamMb;
            CpuMax = Math.Max(CpuMax, l.Cpu); RamMax = Math.Max(RamMax, l.RamMb); Players = Math.Max(Players, l.Players);
            if (l.Tps is not { } tps) return;
            TickN++; Tps += tps; TpsMin = Math.Min(TpsMin, tps);
            Mspt += l.Mspt ?? 0; MsptMax = Math.Max(MsptMax, l.Mspt ?? 0);
        }

        public void Add(Minute m)
        {
            N++; Cpu += m.Cpu; Ram += m.Ram;
            CpuMax = Math.Max(CpuMax, m.CpuMax); RamMax = Math.Max(RamMax, m.RamMax); Players = Math.Max(Players, m.Players);
            if (m.Tps is not { } tps) return;
            TickN++; Tps += tps; TpsMin = Math.Min(TpsMin, m.TpsMin ?? tps);
            Mspt += m.Mspt ?? 0; MsptMax = Math.Max(MsptMax, m.MsptMax ?? 0);
        }

        double? Tick(double v) => TickN == 0 ? null : Math.Round(v, 1);
        public Minute Minute(long at) => new(at, Math.Round(Cpu / N, 1), Math.Round(CpuMax, 1), Math.Round(Ram / N), Math.Round(RamMax), Players,
            Tick(Tps / TickN), Tick(TpsMin), Tick(Mspt / TickN), Tick(MsptMax));
    }

    /// <summary>One line of the file; At counts minutes since 1970.</summary>
    internal sealed record Minute(long At, double Cpu, double CpuMax, double Ram, double RamMax, int Players, double? Tps, double? TpsMin, double? Mspt, double? MsptMax)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{At},{Cpu},{CpuMax},{Ram},{RamMax},{Players},{Tps},{TpsMin},{Mspt},{MsptMax}");

        /// <summary>Null for a line cut short when the PC lost power, or changed by hand.</summary>
        public static Minute? Parse(string line)
        {
            var p = line.Split(',');
            if (p.Length != 10 || !long.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                || !int.TryParse(p[5], NumberStyles.None, CultureInfo.InvariantCulture, out var players)) return null;
            double? D(int i) => double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
            return D(1) is { } cpu && D(2) is { } cpuMax && D(3) is { } ram && D(4) is { } ramMax
                ? new(at, cpu, cpuMax, ram, ramMax, players, D(6), D(7), D(8), D(9)) : null;
        }
    }

    /// <summary>A look with the ticks the way the server reports them: a tick rate set to 10 that holds 10 is as good as 20.</summary>
    public static Look From(double cpu, double ramMb, int players, System.Text.Json.Nodes.JsonObject? perf)
    {
        double? N(string k) => GameItem.Number(perf?[k]);
        bool On(string k) => perf?[k] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out bool b) && b;
        if (N("tps") is not { } tps || On("paused") || On("frozen") || On("sprinting")) return new(cpu, ramMb, players);
        if (N("stalledMs") > 0) tps = 0;
        return new(cpu, ramMb, players, Math.Clamp(tps / (N("target") is > 0 and var t ? t : 20) * 20, 0, 20), N("mspt"));
    }

    readonly string _dir = Path.Combine(serverDir, ".hostpilot", "performance");
    readonly object _gate = new();
    Sum _now = new();
    long _minute;

    static long MinuteOf(DateTimeOffset at) => at.ToUnixTimeSeconds() / 60;
    string FileOf(long minute) => Path.Combine(_dir, DateTimeOffset.FromUnixTimeSeconds(minute * 60).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");

    /// <summary>Called every couple of seconds while the server runs.</summary>
    public void Add(Look look, DateTimeOffset at)
    {
        lock (_gate)
        {
            var minute = MinuteOf(at);
            if (minute != _minute) { Write(); _minute = minute; }
            _now.Add(look);
        }
    }

    /// <summary>The server stopped: what's left of this minute goes to the file too.</summary>
    public void Flush() { lock (_gate) Write(); }

    void Write()
    {
        if (_now.N == 0) return;
        var line = _now.Minute(_minute).ToString();
        _now = new();
        try
        {
            var file = FileOf(_minute);
            if (!File.Exists(file)) { Directory.CreateDirectory(_dir); Prune(_minute); }
            File.AppendAllText(file, line + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a full disk mustn't bother the server; that minute is a gap
    }

    void Prune(long now)
    {
        var oldest = Path.GetFileName(FileOf(now - KeepDays * 1440L));
        foreach (var f in Directory.GetFiles(_dir, "????-??-??.csv"))
            if (string.CompareOrdinal(Path.GetFileName(f), oldest) < 0) File.Delete(f);
    }

    /// <summary>The last <paramref name="hours"/> in at most about <paramref name="most"/> points, oldest first; times are milliseconds since 1970.</summary>
    public (int minutes, List<Point> points, Summary summary) Read(int hours, DateTimeOffset now, TimeZoneInfo? zone = null, int most = 180)
    {
        hours = Math.Clamp(hours, 1, KeepDays * 24);
        long to = MinuteOf(now), from = to - hours * 60L;
        var step = Math.Max(1, (int)Math.Ceiling(hours * 60.0 / most));
        var all = Minutes(from, to);

        var points = all.GroupBy(m => m.At / step).OrderBy(g => g.Key).Select(g =>
        {
            var sum = new Sum();
            foreach (var m in g) sum.Add(m);
            var x = sum.Minute(g.Key * step);
            return new Point(x.At * 60_000, x.Cpu, x.CpuMax, x.Ram, x.RamMax, x.Players, x.Tps, x.TpsMin, x.Mspt, x.MsptMax);
        }).ToList();

        var top = all.Where(m => m.Players > 0).MaxBy(m => m.Players);
        var hour = all.Where(m => m.Players > 0)
            .GroupBy(m => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(m.At * 60), zone ?? TimeZoneInfo.Local).Hour)
            .OrderByDescending(g => g.Sum(m => m.Players)).ThenBy(g => g.Key).FirstOrDefault()?.Key;
        return (step, points, new Summary(all.Select(m => m.At).Distinct().Count(), all.Count(m => m.Tps < 18), top?.Players ?? 0, top == null ? null : top.At * 60_000, hour,
            all.Count == 0 ? 0 : all.Max(m => m.CpuMax), all.Count == 0 ? 0 : all.Max(m => m.RamMax)));
    }

    List<Minute> Minutes(long from, long to)
    {
        var all = new List<Minute>();
        lock (_gate)
        {
            for (var day = from / 1440; day <= to / 1440; day++)
            {
                var file = FileOf(day * 1440);
                try
                {
                    if (!File.Exists(file)) continue;
                    foreach (var l in File.ReadLines(file))
                        if (Minute.Parse(l) is { } m && m.At > from && m.At <= to) all.Add(m);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (_now.N > 0 && _minute > from && _minute <= to) all.Add(_now.Minute(_minute));
        }
        return all;
    }
}

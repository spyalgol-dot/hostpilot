using System.Globalization;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// "Why is it laggy?" in plain words. Lag has three places it can come from, and each needs something else: the
/// server (ticks take too long), this PC or its internet, or one friend's own connection. This says which, and
/// what to press. Only reads what HostPilot already measures, so it's free to ask often.
/// </summary>
public static partial class LagReport
{
    /// <summary>One press: settings, mods, direct (Arg: the friend's address), relay, or goto (Arg: a tab).</summary>
    public sealed record Fix(string Id, string Label, string? Arg = null);

    /// <summary>Where: whose side it's on, in words ("This server", "This PC", "Sam's connection").</summary>
    public sealed record Cause(string Id, string Where, string Level, string Title, string Text, Fix? Fix = null);

    /// <summary>Level: good, info, warn, bad, or off when there's nothing to measure.</summary>
    public sealed record Report(string Level, string Headline, string Text, List<Cause> Causes);

    /// <summary>Ping is null without HostPilot Link; Relay is the relay's name when Tailscale can't go direct.</summary>
    public sealed record Friend(string Name, string? Ip, int? Ping, bool Relayed, string? Relay = null);

    public sealed record Facts
    {
        public bool Running { get; init; }
        /// <summary>Null when this kind of server can't say (no HostPilot Link).</summary>
        public double? Tps { get; init; }
        public double Target { get; init; } = 20;
        public long StalledMs { get; init; }
        /// <summary>Paused, frozen or sprinting: the odd tick rate is on purpose.</summary>
        public string? OnPurpose { get; init; }
        /// <summary>How long each hiccup of the last ten minutes lasted, in ms.</summary>
        public List<int> Hiccups { get; init; } = [];
        /// <summary>Percent of the whole PC.</summary>
        public double ServerCpu { get; init; }
        public double? PcCpu { get; init; }
        public long? FreeMb { get; init; }
        public string? Work { get; init; }
        public bool BotHere { get; init; }
        public bool CanAddMods { get; init; }
        public List<Checkup.Finding> Settings { get; init; } = [];
        public List<Friend> Friends { get; init; } = [];
    }

    internal const int Window = 10; // minutes of log to look back over

    public static Report Explain(Facts f)
    {
        if (!f.Running) return new("off", "The server is off", "Start it, play for a minute or two, then look here.", []);
        if (f.StalledMs > 0)
            return new("bad", "The server is stuck",
                $"Nothing in the world has moved for {Seconds(f.StalledMs)}. A mod, a plugin or a slow disk is holding it up. " +
                "If it isn't back within a minute, press Restart at the top.", []);

        var causes = new List<Cause>();
        var ratio = f.Tps is { } t && f.OnPurpose == null ? t / Math.Max(1, f.Target) : 1;
        var slow = ratio < 0.95;
        // One short hiccup is normal (someone joined, a save); a few, or one long one, is what people notice.
        var hiccups = f.Hiccups.Count >= 3 || f.Hiccups.Any(ms => ms >= 5000);
        if (slow || hiccups) Server(f, causes);
        // A slow server answers pings late too, so everyone's ping looks bad then: only blame a connection when it isn't.
        Connections(f, causes, trustPing: !slow);

        if (slow)
        {
            var pct = Math.Max(1, (int)Math.Round(ratio * 100));
            return new(ratio < 0.8 ? "bad" : "warn", ratio < 0.8 ? "The server can't keep up" : "The server is a little behind",
                $"The world runs at {pct}% of normal speed for everyone, so mobs, blocks and hits come late. The likeliest reason is first.", causes);
        }
        if (hiccups)
            return new("warn", $"The server froze {(f.Hiccups.Count == 1 ? "once" : $"{f.Hiccups.Count} times")} in the last {Window} minutes",
                $"The longest was {Seconds(f.Hiccups.Max())}. Everyone feels it at the same moment. The likeliest reason is first.", causes);
        if (causes.Any(c => c.Level != "info"))
            return new("warn", causes[0].Id == "upload" ? "Your internet looks busy" : causes.Count == 1 ? $"The server is fine. {causes[0].Title}" : "The server is fine. Some connections are slow",
                "The world runs at full speed, so this is about how fast messages travel, not about the server.", causes);
        return new("good", "No lag right now",
            (f.OnPurpose ?? (f.Tps == null
                ? $"The server hasn't fallen behind in the last {Window} minutes."
                : f.Friends.Any(x => x.Ping != null) ? "The world runs at full speed and everyone's connection is quick." : "The world runs at full speed."))
            + " If one person's game still stutters, it's that PC's graphics: lower the render distance in their own video settings.", causes);
    }

    static void Server(Facts f, List<Cause> to)
    {
        if (f.Work != null)
            to.Add(new("work", "This server", "warn", $"HostPilot is {f.Work}", "That reads and writes a lot at once. It passes by itself when it's done."));
        if (f.FreeMb < 1024)
            to.Add(new("memory", "This PC", "bad", "This PC is almost out of memory",
                $"Only {f.FreeMb} MB is free, so Windows moves memory to the disk, which is far slower. Close other programs and browser tabs first."));
        var others = f.PcCpu - f.ServerCpu;
        if (f.PcCpu >= 85 && others >= 50)
            to.Add(new("busy", "This PC", "bad", "Other programs are using this PC",
                $"The processor is {f.PcCpu:0}% busy and {others:0}% of that isn't the server. Your own game counts too: limit its frame rate to 60, and close what you don't need."));
        if (f.BotHere)
            to.Add(new("bot", "This PC", "warn", "The Bot plays on this PC too", "It runs a whole second Minecraft. Turn it off on this server while friends are on."));
        var heavy = f.Settings.Where(s => s.Id is "view" or "sim" or "sync").ToList();
        if (heavy.Count > 0)
            to.Add(new("settings", "This server", "bad", heavy.Count == 1 ? heavy[0].Title : $"{heavy.Count} settings make it work too hard",
                heavy.Count == 1 ? heavy[0].Text : string.Join(". ", heavy.Select(h => h.Title)) + ". HostPilot sets them to what suits a group of friends.",
                new("settings", heavy.Count == 1 ? heavy[0].FixLabel! : "Fix them")));
        foreach (var c in f.Settings.Where(s => s.Id == "conflict"))
            to.Add(new("conflict", "This server", c.Level, c.Title, c.Text, new("goto", "Open Mods", "mods")));
        if (f.CanAddMods)
            to.Add(new("mods", "This server", "warn", "The speed-up mods aren't installed",
                "Lithium and FerriteCore make the same world cost less work and memory. Friends don't need them.", new("mods", "Add them")));
        to.Add(new("explore", "This server", "info", "Someone may be exploring new land",
            "Making new land is the heaviest thing a server does. Generating the world ahead of time ends those freezes for good.", new("goto", "Open World & backups", "world")));
        to.Add(new("world", "This server", "info", "Something in the world may be heavy",
            "Big animal pens, mob farms, piles of dropped items and always-running redstone all cost time. Thin them out and see if it helps."));
    }

    static void Connections(Facts f, List<Cause> to, bool trustPing)
    {
        // The host's own game sits on this PC and never has a slow line.
        var friends = f.Friends.Where(x => x.Ip is not ("127.0.0.1" or "::1" or "0:0:0:0:0:0:0:1")).ToList();
        var straight = friends.Where(x => !x.Relayed).ToList();
        var slow = trustPing ? straight.Where(x => x.Ping >= 150).ToList() : [];
        // Everyone slow at once has one thing in common: this end of the line.
        if (slow.Count >= 2 && slow.Count == straight.Count)
        {
            to.Add(new("upload", "Your internet", "warn", $"All {slow.Count} friends have a slow connection at once",
                $"Their pings are {slow.Min(x => x.Ping)} to {slow.Max(x => x.Ping)} ms, so it's probably your end. Pause uploads, cloud sync and streams on your network, and use a cable instead of Wi-Fi."));
            slow = [];
        }
        foreach (var x in slow)
            to.Add(new($"ping:{x.Name}", $"{x.Name}'s connection", "warn", $"{x.Name}'s connection is slow",
                $"Messages take {x.Ping} ms to reach {x.Name} and back; under 100 feels good. It's usually Wi-Fi, a download or a VPN on their side, or they live far away. A cable helps most."));

        var relayed = friends.Where(x => x.Relayed && (x.Ping == null || !trustPing || x.Ping >= 100)).ToList();
        foreach (var x in relayed)
            to.Add(new($"relay:{x.Name}", $"{x.Name}'s connection", trustPing && x.Ping != null ? "warn" : "info", $"{x.Name} takes a detour to reach you",
                $"Their connection goes through Tailscale's {(x.Relay is { Length: > 0 } r ? r + " " : "")}relay instead of straight to this PC" +
                (trustPing && x.Ping != null ? $" ({x.Ping} ms)." : ".") + " HostPilot can keep trying for a direct path.", new("direct", "Connect directly", x.Ip)));
        if (relayed.Count > 0)
            to.Add(new("relay", "This server", "info", "Send relayed friends less at once",
                "If a direct path doesn't work, smaller bursts of data make the detour steadier. It only lowers settings.", new("relay", "Smooth over relay")));
    }

    static string Seconds(long ms) => ms < 10_000 ? $"{(ms / 1000.0).ToString("0.#", CultureInfo.InvariantCulture)} seconds" : $"{ms / 1000} seconds";

    // ---------- where the facts come from ----------

    public static async Task<Report> RunAsync(ServerInstance s) => Explain(await FactsAsync(s));

    static async Task<Facts> FactsAsync(ServerInstance s)
    {
        if (s.State != ServerState.Running) return new();
        var perf = s.Link?.Perf;
        bool On(string key) => (bool?)perf?[key] == true;
        var log = s.Log();
        var (pcCpu, freeMb) = SystemInfo.Load();
        return new Facts
        {
            Running = true,
            Tps = (double?)perf?["tps"], Target = (double?)perf?["target"] ?? 20, StalledMs = (long?)(double?)perf?["stalledMs"] ?? 0,
            OnPurpose = On("paused") ? "Nobody is online, so the world is paused until someone joins."
                : On("frozen") ? "The world is frozen on purpose (/tick freeze)." : On("sprinting") ? "The world is racing ahead on purpose (/tick sprint)." : null,
            Hiccups = Hiccups(log, DateTime.Now.TimeOfDay),
            ServerCpu = s.Cpu, PcCpu = pcCpu, FreeMb = freeMb, Work = s.Work, BotHere = BotPlayer.ServerId == s.Id,
            CanAddMods = Optimizer.Missing(s).Count > 0, Settings = Checkup.Run(s), Friends = await FriendsAsync(s, log),
        };
    }

    static async Task<List<Friend>> FriendsAsync(ServerInstance s, List<string> log)
    {
        var peers = s.Players.Count > 0 && Tailscale.Installed ? (await Tailscale.StatusAsync())?.ByIp : null;
        Friend Make(string name, string? ip, int? ping) =>
            ip != null && peers != null && peers.TryGetValue(ip, out var p) && !p.Direct ? new(name, ip, ping, true, p.Relay) : new(name, ip, ping, false);
        if (s.Link is { } link)
            return link.Players.Values.Where(p => p.Info != null).Select(p => Make(p.Name, (string?)p.Info!["ip"], (int?)(double?)p.Info["ping"])).OrderBy(x => x.Name).ToList();
        var ips = Addresses(log);
        return s.Players.Select(n => Make(n, ips.GetValueOrDefault(n), null)).ToList();
    }

    /// <summary>Who joined from where, from the server's own log lines: the only place Paper, Forge and the rest tell it.</summary>
    internal static Dictionary<string, string> Addresses(IEnumerable<string> log)
    {
        var ips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in log)
            if (LoginRegex().Match(l) is { Success: true } m) ips[m.Groups[1].Value] = m.Groups[2].Value;
        return ips;
    }

    /// <summary>
    /// The "Can't keep up!" lines of the last ten minutes, on every kind of Minecraft server. The first minute after a
    /// start doesn't count: loading the world always falls behind for a moment.
    /// </summary>
    internal static List<int> Hiccups(IEnumerable<string> log, TimeSpan now)
    {
        var found = new List<(TimeSpan at, int ms)>();
        TimeSpan? started = null;
        foreach (var l in log)
        {
            if (TimeRegex().Match(l) is not { Success: true } t) continue;
            var at = new TimeSpan(int.Parse(t.Groups[1].Value), int.Parse(t.Groups[2].Value), int.Parse(t.Groups[3].Value));
            if (DoneRegex().IsMatch(l)) { started = at; found.Clear(); }
            else if (BehindRegex().Match(l) is { Success: true } b && int.TryParse(b.Groups[1].Value, out var ms)
                     && (started is not { } from || Since(from, at) >= TimeSpan.FromMinutes(1)))
                found.Add((at, ms));
        }
        return found.Where(x => Since(x.at, now) <= TimeSpan.FromMinutes(Window)).Select(x => x.ms).ToList();
    }

    /// <summary>Log lines carry a time but no date, so past midnight counts on.</summary>
    static TimeSpan Since(TimeSpan then, TimeSpan now) => now >= then ? now - then : now - then + TimeSpan.FromDays(1);

    // Everything before "]: " is the server's own; a "<" there would be chat, which players write.
    [GeneratedRegex(@"^\[[^<\]]*?(\d{1,2}):(\d\d):(\d\d)")]
    private static partial Regex TimeRegex();
    [GeneratedRegex(@"^\[[^<]*?\]: Can't keep up!.* Running (\d+)ms")]
    private static partial Regex BehindRegex();
    [GeneratedRegex(@"^\[[^<]*?\]: Done \(")]
    private static partial Regex DoneRegex();
    [GeneratedRegex(@"^\[[^<]*?\]: (\.?\w{1,16})\[/\[?([\d.]+|[\da-fA-F:]+)(?:%\w+)?\]?:\d+\] logged in with entity id")]
    private static partial Regex LoginRegex();
}

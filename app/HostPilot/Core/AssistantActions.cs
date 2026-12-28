using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// What the assistant can do, not only talk about: a fixed list, each checked here and worded by HostPilot. The AI (or
/// a plain sentence like "restart the server") only picks from it. Nothing runs until the host presses the button on
/// what <see cref="OfferAsync"/> describes, and it's checked again then. Console lines the AI reads can hold what players
/// typed, so things that hand out power (op, unban, who may join without an account) aren't on the list at all.
/// </summary>
public static partial class AssistantActions
{
    /// <summary>One thing to do: Do is from <see cref="Names"/>, Name and Value are what it's done with.</summary>
    public sealed record Act(string Do, string? Name = null, string? Value = null);

    /// <summary>What the panel shows before anything happens. Button is the yes.</summary>
    public sealed record Offer(string Do, string? Name, string? Value, string Title, string Detail, string Button)
    {
        /// <summary>A console command, shown exactly as it will be sent.</summary>
        public string? Command { get; init; }
        /// <summary>It can change many blocks, so a backup comes first.</summary>
        public bool Big { get; init; }
    }

    /// <summary>What came of it: a line to show, or work that goes on in the background.</summary>
    public sealed record Done(string Text, ServerManager.Job? Job = null)
    {
        /// <summary>The panel's own look: only the panel can change it.</summary>
        public string? Theme { get; init; }
        /// <summary>Its place in <see cref="Chaos.Done"/>.</summary>
        public string? Id { get; init; }
        public bool CanUndo { get; init; }
    }

    public static readonly string[] Names =
        ["start", "stop", "restart", "backup", "setting", "memory", "sleep_after", "backup_every", "restart_daily", "say", "kick", "whitelist_add", "weather", "time", "add", "update_addons", "give", "teleport", "theme", "command", "play"];

    /// <summary>The panel's looks (wwwroot/ui.js).</summary>
    internal static readonly (string id, string name)[] Themes = [("auto", "Match my computer"), ("ember", "Ember"), ("obsidian", "Obsidian"), ("midnight", "Midnight"),
        ("moss", "Moss"), ("dusk", "Dusk"), ("latte", "Latte"), ("linen", "Linen"), ("sky", "Sky")];

    enum Kind { Choice, Number, Switch, Text }

    /// <param name="Property">In server.properties; null for a game rule, which lives in the world.</param>
    /// <param name="Live">The command that changes it at once; without one it counts from the next start.</param>
    sealed record Setting(string Name, string Says, Kind Kind, string? Property = null, string? Live = null, string? Rule = null, string[]? Choices = null, int Min = 0, int Max = 0);

    static readonly Setting[] Settings =
    [
        new("difficulty", "Difficulty", Kind.Choice, "difficulty", "difficulty {0}", Choices: ["peaceful", "easy", "normal", "hard"]),
        new("gamemode", "Game mode for new players", Kind.Choice, "gamemode", "defaultgamemode {0}", Choices: ["survival", "creative", "adventure", "spectator"]),
        new("max_players", "Most players at once", Kind.Number, "max-players", Min: 1, Max: 500),
        new("view_distance", "View distance", Kind.Number, "view-distance", Min: 3, Max: 32),
        new("simulation_distance", "Simulation distance", Kind.Number, "simulation-distance", Min: 3, Max: 32),
        new("spawn_protection", "Protected blocks around spawn", Kind.Number, "spawn-protection", Min: 0, Max: 1000),
        new("whitelist", "Whitelist", Kind.Switch, "white-list", "whitelist"),
        new("flight", "Flying", Kind.Switch, "allow-flight"),
        new("message", "Message in the server list", Kind.Text, "motd"),
        new("pvp", "Players can hurt each other", Kind.Switch, "pvp", Rule: "pvp"),
        new("keep_inventory", "Keep items after dying", Kind.Switch, Rule: "keepinventory"),
        new("mob_griefing", "Mobs can break blocks", Kind.Switch, Rule: "mobgriefing"),
    ];

    static InvalidOperationException No(string why) => new(why);
    static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    // ---------- checking and wording ----------

    /// <summary>Checks one action against this server and words it. Throws with a plain reason when it can't be done.</summary>
    /// <param name="on">In a plan: whether the server is on by then. Null: as it is now.</param>
    public static async Task<Offer> OfferAsync(ServerInstance? server, Act act, CancellationToken ct = default, bool? on = null)
    {
        if (act.Do == "theme") return ThemeOffer(act);
        var s = server ?? throw No("Open a server first, then ask me again.");
        var name = s.Config.Name;
        var value = act.Value?.Trim();
        var running = on ?? s.State == ServerState.Running;
        var isOn = on ?? s.IsRunning;
        var here = s.Players.Count == 0 ? "" : $" {Plural(s.Players.Count, "player is", "players are")} online and will be disconnected.";
        Offer Make(string title, string detail, string button, string? n = null, string? v = null) => new(act.Do, n, v, title, detail.Trim(), button);
        void Minecraft() { if (!s.IsMinecraft) throw No($"I can only do that on Minecraft servers. {name} runs {s.Game.Name}."); }
        void Running() { if (!running) throw No($"{name} isn't running. Start it first, then ask me again."); }

        switch (act.Do)
        {
            case "start":
                if (on ?? s.State is ServerState.Running or ServerState.Starting) throw No($"{name} is already on.");
                if (s.Work is { } work) throw No($"HostPilot is still {work}. Try again when that's done.");
                return Make($"Start {name}", "Friends can join once it's up.", "Start");
            case "stop":
                if (!isOn && (on == false || s.State is ServerState.Stopped)) throw No($"{name} is already off.");
                return Make($"Stop {name}", $"The world is saved first.{here}", "Stop");
            case "restart":
                if (!isOn) throw No($"{name} is off. Ask me to start it instead.");
                return Make($"Restart {name}", $"The world is saved first.{here}{(here == "" ? "" : " They can join again in a minute or so.")}", "Restart");
            case "backup":
                if (!s.IsMinecraft && s.Game.SaveDir == null) throw No($"HostPilot can't back up {s.Game.Name} yet.");
                return Make($"Back up {name}", "Makes a backup now. It shows on the Backups page.", "Back up");
            case "setting":
                Minecraft();
                return SettingOffer(s, act.Name, value, running, Make);
            case "memory":
            {
                Minecraft();
                var mb = Megabytes(value) ?? throw No("Say how much memory, like 6 GB.");
                var most = MostMemory();
                if (mb < 1024) throw No("A server needs at least 1 GB of memory.");
                if (mb > most) throw No($"This PC can give a server {most / 1024.0:0.#} GB at most, so Windows keeps some for itself.");
                if (mb == s.Config.RamMb) throw No($"{name} already has {Gb(mb)}.");
                return Make($"Give {name} {Gb(mb)} of memory", $"It has {Gb(s.Config.RamMb)} now. Counts from the next start.", "Change it", null, mb.ToString(CultureInfo.InvariantCulture));
            }
            case "sleep_after":
            {
                Minecraft();
                var min = Whole(value, 0, 1440, "Say how many minutes, up to 1440.");
                return min == 0 ? Make($"Keep {name} awake", "It stays on even when nobody is playing.", "Change it", null, "0")
                    : Make($"Let {name} sleep when it's empty", $"After {Plural(min, "minute", "minutes")} with nobody online it stops, and starts again when a friend joins.", "Change it", null, $"{min}");
            }
            case "backup_every":
            {
                var h = Whole(value, 0, 168, "Say how many hours between backups, up to 168.");
                return h == 0 ? Make($"Stop automatic backups of {name}", "Only backups you make yourself are kept from then on.", "Turn off", null, "0")
                    : Make($"Back up {name} every {(h == 1 ? "hour" : $"{h} hours")}", $"It's {(s.Config.BackupEveryHours == 0 ? "off" : $"every {s.Config.BackupEveryHours} hours")} now.", "Change it", null, $"{h}");
            }
            case "restart_daily":
            {
                var at = Clock(value) ?? throw No("Say a time, like 5:00 or 5 am.");
                if (s.Config.Schedule.Any(t => t.Action == "restart" && t.Time == at)) throw No($"{name} already restarts every day at {at}.");
                return Make($"Restart {name} every day at {at}", "Players are warned 5 minutes and 1 minute before. You can remove it again in Settings, under the schedule.", "Add it", null, at);
            }
            case "say":
                Minecraft(); Running();
                if (Line(value, 200) is not { Length: > 0 } words) throw No("Say what the message should be.");
                return Make("Say this to everyone online", $"“{words}”", "Send", null, words);
            case "kick":
            {
                Minecraft(); Running();
                var who = s.Players.FirstOrDefault(p => string.Equals(p, (act.Name ?? value)?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw No("I don't see a player with that name online.");
                return Make($"Kick {who}", "They're disconnected, and can join again.", "Kick", who);
            }
            case "whitelist_add":
            {
                Minecraft(); Running();
                var who = (act.Name ?? value)?.Trim();
                if (!PlayerLines.IsName(who)) throw No("That isn't a Minecraft name.");
                return Make($"Put {who} on the whitelist", $"{who} can join even while the whitelist is on.", "Add", who);
            }
            case "weather":
                Minecraft(); Running();
                value = value?.ToLowerInvariant() switch { "clear" or "sun" or "sunny" => "clear", "rain" or "rainy" => "rain", "thunder" or "storm" or "thunderstorm" => "thunder", _ => throw No("The weather can be clear, rain or thunder.") };
                return Make($"Set the weather to {value}", "Right away.", "Change it", null, value);
            case "time":
                Minecraft(); Running();
                value = value?.ToLowerInvariant() is "day" or "noon" or "night" or "midnight" ? value.ToLowerInvariant() : throw No("The time can be day, noon, night or midnight.");
                return Make($"Set the time to {value}", "Right away, for everyone.", "Change it", null, value);
            case "add":
                Minecraft();
                return await AddOfferAsync(s, act.Name ?? value, Make, ct);
            case "update_addons":
            {
                Minecraft();
                var what = ServerTypes.AddonDir(s.Config) ?? throw No($"{name} takes no mods or plugins, so there's nothing to update.");
                if (isOn) throw No($"Stop {name} first, then ask me again. Files can't be replaced while the server uses them.");
                return Make($"Update the {what} on {name}", "Each one that has a newer version. You can undo it on the same page.", "Update");
            }
            case "give":
            {
                Minecraft(); Running();
                var who = Online(s, act.Name);
                var (id, item, count) = await ItemAsync(s, value, ct);
                return Make($"Give {who} {count} {item}", "Straight into the inventory, as much as there's room for.", "Give", who, $"{count} {id}");
            }
            case "teleport":
            {
                Minecraft(); Running();
                var who = Online(s, act.Name);
                if (value?.ToLowerInvariant() is "spawn" or "the spawn" or "world spawn" or "the world spawn")
                    return Spawn(s) is null ? throw No("I can't find where this world's spawn is.") : Make($"Teleport {who} to the world spawn", "Right away.", "Teleport", who, "spawn");
                var to = Online(s, value, one: true);
                if (to == who) throw No("That's the same player twice.");
                return Make($"Teleport {who} to {to}", "Right away.", "Teleport", who, to);
            }
            case "command":
            {
                Minecraft(); Running();
                var c = ChaosCommands.Check(value ?? act.Name);
                return Make($"Run a command on {name}", c.Says, "Run it", null, c.Command) with { Command = c.Command, Big = c.Big };
            }
            case "play":
            {
                Minecraft(); Running();
                var g = Fun.Find(act.Name) ?? throw No($"I can start these: {string.Join(", ", Fun.All.Where(x => x.Start != null).Select(x => Fun.Script(x).Title))}.");
                var title = Fun.Script(g).Title;
                if (value?.ToLowerInvariant() is "stop" or "off")
                    return g.Stop == null ? throw No($"{title} has no stop, it ends by itself.") : Make($"Stop {title}", "The round ends for everyone.", "Stop", g.Id, "stop");
                if (on == null && Fun.Not(s, g, true, s.Players.Count) is { } why) throw No(why);
                return Make($"Start {title}", Fun.Script(g).Description, "Start", g.Id);
            }
            default: throw No("That isn't something I can do.");
        }
    }

    static Offer ThemeOffer(Act act)
    {
        var want = Squash(act.Value);
        var t = Themes.FirstOrDefault(t => t.id == want || Squash(t.name) == want || want switch { "dark" => t.id == "ember", "light" => t.id == "latte", "system" or "windows" or "automatic" => t.id == "auto", _ => false });
        if (t.id == null) throw No($"I know these themes: {string.Join(", ", Themes.Select(x => x.name))}.");
        var now = Themes.Any(x => x.id == act.Name) ? act.Name : null; // what the panel shows, so it can go back
        if (now == t.id) throw No($"It already looks like that: {t.name}.");
        return new("theme", now, t.id, $"Theme: {t.name}", "Only how HostPilot looks on this PC.", "Change it");
    }

    /// <summary>Someone who is on right now, spelled as the server does, or "everyone".</summary>
    static string Online(ServerInstance s, string? who, bool one = false)
    {
        who = who?.Trim() ?? "";
        if (who.ToLowerInvariant() is "everyone" or "everybody" or "all" or "all players")
            return one ? throw No("Say one player to go to.") : s.Link?.Players.IsEmpty == false ? "everyone" : throw No("Nobody is online right now.");
        return s.Link?.Players.Values.FirstOrDefault(p => string.Equals(p.Name, who, StringComparison.OrdinalIgnoreCase))?.Name
            ?? throw No(s.Link == null ? "HostPilot is still connecting to the server. Try again in a moment." : "I don't see a player with that name online.");
    }
    static List<string> Uuids(ServerInstance s, string who) => [.. s.Link!.Players.Values.Where(p => who == "everyone" || p.Name == who).Select(p => p.Uuid)];
    static (int x, int y, int z)? Spawn(ServerInstance s) => LevelDat.Read(s.WorldDir).Spawn;

    /// <summary>Tests put their own items here.</summary>
    internal static Func<ServerInstance, CancellationToken, Task<List<(string id, string name)>>> ItemsAsync = async (s, ct) =>
        (await ItemArt.ForAsync(s, ct: ct)).Items.Select(i => (i.Id, i.Name)).ToList();

    /// <summary>"64 diamonds", "a stack of oak planks", "3 create:cogwheel": which item that is on this server, and how many.</summary>
    static async Task<(string id, string name, int count)> ItemAsync(ServerInstance s, string? value, CancellationToken ct)
    {
        var m = Regex.Match(Line(value, 80), @"^(?:(\d{1,4})|(a stack)|(an?|some|the))?(?: ?x)?(?: of)? ?(.+)$", RegexOptions.IgnoreCase);
        var words = m.Success ? m.Groups[4].Value.Trim() : "";
        if (words.Length == 0) throw No("Say what to give, like 16 torches.");
        if (Squash(words).Contains("commandblock")) throw No("I leave blocks that run commands alone.");
        var all = await ItemsAsync(s, ct);
        var hit = all.FirstOrDefault(i => i.id == words.ToLowerInvariant());
        if (hit.id == null)
        {
            var tries = Singular(Squash(words)).ToList();
            foreach (var t in tries)
                if ((hit = all.FirstOrDefault(i => Squash(i.name) == t || i.id.StartsWith("minecraft:") && Squash(i.id[10..]) == t)).id != null) break;
            // One item only with those words in it, like "netherite sword" for a mod's own name.
            if (hit.id == null && all.Where(i => tries.Any(t => t.Length > 3 && Squash(i.name).Contains(t))).Take(2).ToList() is [var only]) hit = only;
        }
        // Without the game's own list (no internet yet) the server has the last word.
        if (hit.id == null && !all.Any(i => i.id.StartsWith("minecraft:")) && words.ToLowerInvariant().Replace(' ', '_') is var id && GameItem.IsId(id))
            hit = (id.Contains(':') ? id : "minecraft:" + id, GameItem.Nice(id));
        if (hit.id == null) throw No($"I don't know an item called “{words}”. The Players page has them all.");
        var stack = ItemFacts.Stack(hit.id, ItemFacts.Learned(s.Dir));
        var count = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : m.Groups[2].Success ? stack : 1;
        if (count < 1 || count > 36 * stack) throw No($"I can give 1 to {36 * stack} of that.");
        return (hit.id, Line(hit.name, 60), count);
    }

    static IEnumerable<string> Singular(string w)
    {
        yield return w;
        if (w.EndsWith("ies")) yield return w[..^3] + "y";
        if (w.EndsWith("es")) yield return w[..^2];
        if (w.EndsWith('s')) yield return w[..^1];
    }

    static Offer SettingOffer(ServerInstance s, string? name, string? value, bool running, Func<string, string, string, string?, string?, Offer> make)
    {
        var set = Settings.FirstOrDefault(x => x.Name == Plain(name)) ?? throw No("I can't change that setting. The Settings page has all of them.");
        value = set.Kind switch
        {
            Kind.Choice => set.Choices!.FirstOrDefault(c => c == value?.ToLowerInvariant()) ?? throw No($"{set.Says} can be {string.Join(", ", set.Choices![..^1])} or {set.Choices[^1]}."),
            Kind.Number => Whole(value, set.Min, set.Max, $"{set.Says} can be {set.Min} to {set.Max}.").ToString(CultureInfo.InvariantCulture),
            Kind.Switch => OnOff(value) is { } on ? (on ? "true" : "false") : throw No($"{set.Says} can be on or off."),
            _ => Line(value, 120) is { Length: > 0 } text ? text : throw No("Say what it should read."),
        };
        var props = s.Props();
        var property = Property(set, props);
        if (property == null && !running) throw No($"This is a game rule, kept in the world. Start {s.Config.Name} first, then ask me again.");
        var now = property == null ? null : props.Get(property);
        var shown = set.Kind == Kind.Switch ? (value == "true" ? "on" : "off") : set.Kind == Kind.Text ? $"“{value}”" : value;
        if (now == value) throw No($"{set.Says}: that's already {shown}.");
        var was = string.IsNullOrEmpty(now) ? "" : $" It's {(set.Kind == Kind.Switch ? (now == "true" ? "on" : "off") : set.Kind == Kind.Text ? $"“{now}”" : now)} now.";
        var live = property == null || Command(set, value) != null;
        var open = set.Name == "whitelist" && value == "false" ? "Anyone with the address can join then. " : "";
        return make($"{set.Says}: {shown}", open + (live && running ? "Changes right away." : running ? "Counts from the next restart." : "Counts from the next start.") + was, "Change it", set.Name, value);
    }

    static async Task<Offer> AddOfferAsync(ServerInstance s, string? query, Func<string, string, string, string?, string?, Offer> make, CancellationToken ct)
    {
        var dir = ServerTypes.AddonDir(s.Config) ?? throw No($"{s.Config.Name} is a plain Minecraft server, so it takes no mods or plugins.");
        if (Line(query, 60) is not { Length: > 1 } words) throw No("Say which one, by name.");
        var found = await SearchAsync(words, s, ct);
        // The project's own id: the button must add exactly what the card names, not whatever a second search finds first.
        var hit = found.FirstOrDefault(h => h.slug == words || h.id == words) is { id: not null } exact ? exact
            : found.FirstOrDefault(h => Squash(h.title) == Squash(words) || Squash(h.slug) == Squash(words)) is { id: not null } same ? same
            : found.FirstOrDefault(h => Squash(h.title).Contains(Squash(words)));
        if (hit.id == null) throw No($"I couldn't find “{words}” for {s.Config.Name}. The {(dir == "plugins" ? "Plugins" : "Mods")} page has a search too.");
        return make($"Add {Line(hit.title, 60)}", $"{Line(hit.about, 200)} Comes from Modrinth, with whatever it needs. Counts from the next {(s.IsRunning ? "restart" : "start")}.", "Add it", hit.id, null);
    }

    /// <summary>Tests put their own answers here.</summary>
    internal static Func<string, ServerInstance, CancellationToken, Task<List<(string id, string slug, string title, string about)>>> SearchAsync = async (words, s, ct) =>
        (await Mods.SearchAsync(words, s.Config.McVersion, "mod", s.Config.Loader, ct))?["hits"]?.AsArray()
            .Select(h => (id: (string?)h?["project_id"] ?? "", slug: (string?)h?["slug"] ?? "", title: (string?)h?["title"] ?? "", about: (string?)h?["description"] ?? ""))
            .Where(h => h.id != "").ToList() ?? [];

    // ---------- doing ----------

    /// <summary>The host pressed the button: check once more, then do it.</summary>
    public static async Task<Done> RunAsync(ServerManager mgr, ServerInstance? server, Act act, CancellationToken ct = default)
    {
        // "add" carries a project id by now, looked up again by that id.
        var o = act.Do == "add" ? null : await OfferAsync(server, act, ct);
        if (act.Do == "theme") return new("Changed.") { Theme = o!.Value };
        var s = server ?? throw No("Open a server first, then ask me again.");
        var name = s.Config.Name;
        switch (act.Do)
        {
            case "start": await s.StartAsync(); return new($"{name} is starting.");
            case "stop": await s.StopAsync(); return new($"{name} is off.");
            case "restart": await s.RestartAsync(); return new($"{name} is starting again.");
            case "backup": return new("The backup is under way.", mgr.RunJob($"Back up {name}", log => Backups.CreateAsync(s, "manual", log)!));
            case "setting": return await SetAsync(s, Settings.First(x => x.Name == o!.Name), o!.Value!);
            case "memory": s.UpdateConfig(c => c.RamMb = int.Parse(o!.Value!, CultureInfo.InvariantCulture)); break;
            case "sleep_after": s.UpdateConfig(c => c.SleepAfterMinutes = int.Parse(o!.Value!, CultureInfo.InvariantCulture)); break;
            case "backup_every": s.UpdateConfig(c => c.BackupEveryHours = int.Parse(o!.Value!, CultureInfo.InvariantCulture)); break;
            case "restart_daily": s.UpdateConfig(c => c.Schedule = [.. c.Schedule, new ScheduledTask { Time = o!.Value!, Action = "restart" }]); break;
            case "say": await s.SendAsync($"say {o!.Value}"); return new("Sent.");
            case "kick": await s.SendAsync($"kick {o!.Name}"); return new($"{o.Name} was kicked.");
            case "whitelist_add": await s.SendAsync($"whitelist add {o!.Name}"); return new($"{o.Name} is on the whitelist.");
            case "weather": await s.SendAsync($"weather {o!.Value}"); return new("Changed.");
            case "time": await s.SendAsync($"time set {o!.Value}"); return new("Changed.");
            case "give":
            {
                var cut = o!.Value!.IndexOf(' ');
                var (count, id) = (int.Parse(o.Value[..cut], CultureInfo.InvariantCulture), o.Value[(cut + 1)..]);
                var sizes = ItemFacts.Learned(s.Dir);
                var got = await Gifts.GiveAsync(s, new(Uuids(s, o.Name!), [new(id, count)]), i => ItemFacts.Stack(i, sizes), GameItem.Nice, r => s.Link!.RequestAsync(r));
                if (got.All(g => g.Given == 0)) throw No(got.Select(g => g.Error).FirstOrDefault(e => e != null) ?? "There's no room in the inventory.");
                return new(got.All(g => g.Given == count) ? "Given." : $"Given, but there wasn't room for everything: {got.Sum(g => g.Given)} of {got.Count * count}.");
            }
            case "teleport":
            {
                var to = o!.Value == "spawn" ? null : Uuids(s, o.Value!).FirstOrDefault();
                foreach (var uuid in Uuids(s, o.Name!).Where(u => u != to))
                    if (to != null) await s.Link!.RequestAsync(new JsonObject { ["op"] = "tpTo", ["uuid"] = uuid, ["target"] = to });
                    else
                    {
                        var (x, y, z) = Spawn(s) ?? throw No("I can't find where this world's spawn is.");
                        await s.Link!.RequestAsync(new JsonObject { ["op"] = "tp", ["uuid"] = uuid, ["dim"] = "minecraft:overworld", ["x"] = x + 0.5, ["y"] = y, ["z"] = z + 0.5 });
                        // The spawn can be inside a hill: this puts them on top of whatever is there.
                        if (s.Link!.Players.GetValueOrDefault(uuid)?.Name is { } n && PlayerLines.IsName(n)) await s.SendAsync($"spreadplayers {x} {z} 0 1 false {n}");
                    }
                return new("Done.");
            }
            case "play":
                if (o!.Value == "stop") { await Fun.StopAsync(s, o.Name!); return new("Stopped."); }
                await Fun.StartAsync(s, o.Name!);
                return new($"{Fun.Script(Fun.Get(o.Name)).Title} is on. Have fun!");
            case "command":
            {
                var said = Line(await s.SendAsync(o!.Value!), 300);
                if (ChaosCommands.Failed(said)) throw No($"Minecraft said: {said}");
                return new(said.Length == 0 ? "Done." : said);
            }
            case "add":
            {
                if (ServerTypes.AddonDir(s.Config) == null || act.Name is not { } id || !ProjectId().IsMatch(id)) throw No("That isn't something I can add.");
                return new("It's being added.", mgr.RunJob($"Install on {name}", async log => { await Mods.InstallAsync(s, id, log); return s.Id; }));
            }
            case "update_addons":
                return new("The update is under way.", mgr.RunJob($"Update everything on {name}", async log => { log.Report(await ModUpdates.UpdateAllAsync(s, log, CancellationToken.None)); return s.Id; }));
        }
        s.Push();
        return new("Changed.");
    }

    /// <summary>What puts things back as they are now, worked out before something is done. Null when nothing can.</summary>
    internal static Act? Back(ServerInstance? s, Act act)
    {
        if (act.Do == "theme") return act.Name == null ? null : new("theme", null, act.Name);
        if (s == null) return null;
        string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        switch (act.Do)
        {
            case "setting":
                var set = Settings.FirstOrDefault(x => x.Name == Plain(act.Name));
                return set != null && Property(set, s.Props()) is { } p && s.Props().Get(p) is { Length: > 0 } now ? new("setting", set.Name, now) : null;
            case "play": return act.Value == null && Fun.Find(act.Name) is { Stop: not null } game ? new("play", game.Id, "stop") : null;
            case "memory": return new("memory", null, N(s.Config.RamMb));
            case "sleep_after": return new("sleep_after", null, N(s.Config.SleepAfterMinutes));
            case "backup_every": return new("backup_every", null, N(s.Config.BackupEveryHours));
            case "restart_daily": return new("unschedule", null, Clock(act.Value));
            // Someone who was on it already stays on it.
            case "whitelist_add":
                var list = Path.Combine(s.Dir, "whitelist.json");
                var name = (act.Name ?? act.Value)?.Trim() ?? "";
                try { if (File.Exists(list) && File.ReadAllText(list).Contains($"\"{name}\"", StringComparison.OrdinalIgnoreCase)) return null; }
                catch (IOException) { return null; }
                return new("unwhitelist", name);
            default: return null;
        }
    }

    /// <summary>Does what <see cref="Back"/> wrote down.</summary>
    internal static async Task<Done> PutBackAsync(ServerManager mgr, ServerInstance? s, Act back, CancellationToken ct)
    {
        switch (back.Do)
        {
            case "unschedule" when s != null:
                s.UpdateConfig(c => c.Schedule = [.. c.Schedule.Where(t => t.Action != "restart" || t.Time != back.Value)]);
                s.Push();
                return new("Undone.");
            case "unwhitelist" when s != null:
                if (!PlayerLines.IsName(back.Name)) throw No("That isn't a Minecraft name.");
                if (s.State != ServerState.Running) throw No($"{s.Config.Name} isn't running. Start it first, then ask me again.");
                await s.SendAsync($"whitelist remove {back.Name}");
                return new("Undone.");
            default: return await RunAsync(mgr, s, back, ct) with { Text = "Undone." };
        }
    }

    static async Task<Done> SetAsync(ServerInstance s, Setting set, string value)
    {
        // The whitelist brings everyone who has played here before along, so turning it on locks no friend out.
        if (set.Name == "whitelist") return new(await JoinAsks.SetAsync(s, value == "true"));
        var running = s.State == ServerState.Running;
        var props = s.Props();
        var property = Property(set, props);
        if (property == null)
        {
            // Rules were keepInventory until 1.21.10 and are keep_inventory since: the server says which it has.
            var rule = RuleName().Matches(await s.SendAsync("help gamerule")).Select(m => m.Groups[1].Value).FirstOrDefault(r => Squash(r) == set.Rule)
                ?? throw No("This version of Minecraft has no rule for that.");
            await s.SendAsync($"gamerule {rule} {value}");
            return new("Changed.");
        }
        props.Set(property, value);
        props.Save(Path.Combine(s.Dir, "server.properties"));
        var live = running && Command(set, value) is not null;
        if (live) await s.SendAsync(Command(set, value)!);
        s.Push();
        return new(live ? "Changed." : running ? "Saved. It counts from the next restart." : "Saved.");
    }

    /// <summary>PvP moved from server.properties to a game rule in 26.x: it's wherever this server keeps it.</summary>
    static string? Property(Setting set, PropertiesFile props) => set.Rule == null || set.Property != null && props.Get(set.Property) != null ? set.Property : null;
    static string? Command(Setting set, string value) => set.Live == null ? null : string.Format(CultureInfo.InvariantCulture, set.Live, value);

    // ---------- plain sentences, no AI needed ----------

    /// <summary>"restart the server", "set difficulty to hard": understood without any AI, so it's instant and works before one is set up. Null for anything else.</summary>
    public static Act? FromWords(string text, string? serverName = null)
    {
        var said = Regex.Replace(Line(text, 300), @"[.!?]+$", "").Trim();
        said = Lead().Replace(said, "");
        if (serverName is { Length: > 1 }) said = Regex.Replace(said, $@"\b{Regex.Escape(serverName)}\b", "the server", RegexOptions.IgnoreCase);
        var t = said.ToLowerInvariant();
        const string it = @"(?: (?:my|the|this|it|our))*(?: minecraft)?(?: server)?";
        bool Is(string p) => Regex.IsMatch(t, $"^(?:{p})$");
        Match M(string p) => Regex.Match(t, $"^(?:{p})$");

        if (Is($"(?:start|boot|launch|turn on|open)(?: up)?{it}(?: up| on| again)?(?: now)?")) return new("start");
        if (Is($"(?:stop|shut down|shutdown|turn off|close)(?: down)?{it}(?: down| off)?(?: now)?")) return new("stop");
        if (Is($"(?:restart|reboot){it}(?: now)?")) return new("restart");
        if (Is($"(?:(?:make|create|take|do)(?: me)? a |)back ?up{it}(?: world)?(?: (?:of|for){it}(?: world)?)?(?: now)?")) return new("backup");
        if (M($"back ?up{it}(?: world)? every (\\d+) hours?") is { Success: true } every) return new("backup_every", Value: every.Groups[1].Value);
        if (Is($"back ?up{it}(?: world)? every (?:day|night)")) return new("backup_every", Value: "24");
        if (Is($"back ?up{it}(?: world)? every hour")) return new("backup_every", Value: "1");
        if (M($"restart{it} (?:every (?:day|night|morning)|daily) at (.+)") is { Success: true } daily && Clock(daily.Groups[1].Value) is { } clock) return new("restart_daily", Value: clock);

        if (M(@"(?:set|change|make|put|switch)(?: the)? difficulty(?: to)? (\w+)") is { Success: true } diff) return new("setting", "difficulty", diff.Groups[1].Value);
        if (M($"(?:make|set){it}(?: on| to)? (peaceful|easy|hard)(?: mode)?") is { Success: true } easy) return new("setting", "difficulty", easy.Groups[1].Value);
        if (M(@"(?:set|change|make|switch)(?: the)?(?: default)? ?game ?mode(?: to)? (\w+)") is { Success: true } mode) return new("setting", "gamemode", mode.Groups[1].Value);
        if (M(@"(?:turn|switch) (on|off) (?:the )?(.+)") is { Success: true } sw && Toggle(sw.Groups[2].Value) is { } a) return new("setting", a, sw.Groups[1].Value);
        if (M(@"(?:turn|switch|set) (?:the )?(.+?)(?: to)? (on|off)") is { Success: true } sw2 && Toggle(sw2.Groups[1].Value) is { } b) return new("setting", b, sw2.Groups[2].Value);
        if (M(@"(enable|allow|disable|disallow) (?:the )?(.+)") is { Success: true } en && Toggle(en.Groups[2].Value) is { } c) return new("setting", c, en.Groups[1].Value is "enable" or "allow" ? "on" : "off");
        if (M(@"(?:set|change|make|raise|lower)(?: the)? (view|render|simulation) distance(?: to)? (\d+)") is { Success: true } dist) return new("setting", dist.Groups[1].Value == "simulation" ? "simulation_distance" : "view_distance", dist.Groups[2].Value);
        if (M(@"(?:set|change|make|raise|lower)(?: the)? (?:max(?:imum)?(?: number of)? players|player limit)(?: to)? (\d+)|(?:allow|let)(?: up to)? (\d+) players?(?: in| join)?") is { Success: true } max)
            return new("setting", "max_players", max.Groups[1].Success ? max.Groups[1].Value : max.Groups[2].Value);
        if (M($"(?:give|set|change|raise|lower){it}(?: (?:memory|ram))?(?: to)? (\\d+(?:\\.\\d+)? ?(?:gb|gigs?|gigabytes?|mb))(?: of)?(?: (?:memory|ram))?") is { Success: true } ram) return new("memory", Value: ram.Groups[1].Value);
        if (M(@"(?:make it|set (?:the )?weather(?: to)?) (sunny|clear|rain|rainy|thunder|storm)") is { Success: true } sky) return new("weather", Value: sky.Groups[1].Value);
        if (Is("(?:stop|clear) (?:the )?(?:rain|storm|weather)")) return new("weather", Value: "clear");
        if (M(@"(?:make it|set (?:the )?time(?: to)?) (day|noon|night|midnight)(?:time)?") is { Success: true } time) return new("time", Value: time.Groups[1].Value);
        if (Is($"update (?:all |everything|my |the |every )*(?:mods?|plugins?)?(?: on{it})?") && t != "update") return new("update_addons");

        if (M(@"(?:let'?s )?(start|begin|launch|play|run|stop|end|cancel) (?:(?:a|an|the|our|some|another) )?(?:(?:game|round) of )?(.+?)(?: (?:game|round))?(?: (?:now|again|please))?") is { Success: true } game && Fun.Find(game.Groups[2].Value) is { } fun)
            return new("play", fun.Id, game.Groups[1].Value is "stop" or "end" or "cancel" ? "stop" : null);

        // From here on the words themselves count, so they keep their capitals.
        Match O(string p) => Regex.Match(said, $"^(?:{p})$", RegexOptions.IgnoreCase);
        if (O(@"(?:say|announce|broadcast|tell (?:everyone|everybody|all players|the players))(?: that)?:? (.+)") is { Success: true } say) return new("say", Value: say.Groups[1].Value.Trim('"', '“', '”'));
        if (O(@"kick (?:out )?(\.?\w{1,16})") is { Success: true } kick) return new("kick", kick.Groups[1].Value);
        if (O(@"(?:whitelist|(?:add|put)) (\.?\w{1,16})(?: (?:to|on) (?:the )?whitelist)") is { Success: true } wl) return new("whitelist_add", wl.Groups[1].Value);
        if (O(@"whitelist (\.?\w{1,16})") is { Success: true } wl2 && wl2.Groups[1].Value.ToLowerInvariant() is not ("on" or "off")) return new("whitelist_add", wl2.Groups[1].Value);
        const string who = @"(?!(?:it|the|this|that|them|me|us|my|our|your|a|an)\b)(\.?\w{1,16}|all players)";
        if (O($"give (\\d+ .+|an? .+|some .+) to {who}") is { Success: true } give) return new("give", give.Groups[2].Value, give.Groups[1].Value);
        if (O($"give {who} (.+)") is { Success: true } give2 && !Regex.IsMatch(give2.Groups[2].Value, @"\b(?:op|operator|admin|permissions?|access|creative|rights)\b", RegexOptions.IgnoreCase))
            return new("give", give2.Groups[1].Value, give2.Groups[2].Value);
        if (O($"(?:teleport|tp|bring|send|warp) {who} (?:back )?to (?:the )?(?:(?:world )?(spawn)|(\\.?\\w{{1,16}}))") is { Success: true } tp) return new("teleport", tp.Groups[1].Value, tp.Groups[2].Success ? "spawn" : tp.Groups[3].Value);
        if (O(@"(?:(?:set|change|switch)(?: (?:the|my))? theme(?: to)?|use(?: the)?|switch to(?: the)?|turn on|go) (.+?)(?: (theme|mode))?") is { Success: true } look
            && (look.Groups[2].Success ? look.Groups[2].Value.ToLowerInvariant() == "theme" || Squash(look.Groups[1].Value) is "dark" or "light" : look.Value.Contains("theme", StringComparison.OrdinalIgnoreCase)))
            return new("theme", null, look.Groups[1].Value);
        if (O(@"(?:(?:run|send|type|do|use)(?: the)?(?: command)?:? ?)?(/.+)") is { Success: true } slash) return new("command", null, slash.Groups[1].Value);
        if (O(@"(?:run|send|type)(?: the)? command:? (.+)") is { Success: true } cmd) return new("command", null, cmd.Groups[1].Value.Trim('"', '“', '”', '`'));
        if (O(@"(?:install|add|get|download)(?: me)?(?: the)? (.+?) (?:mod|plugin)") is { Success: true } mod) return new("add", mod.Groups[1].Value);
        if (O(@"install(?: the)? (?:mod |plugin )?(.{2,40})") is { Success: true } mod2) return new("add", mod2.Groups[1].Value);
        return null;
    }

    /// <summary>
    /// Several things in one sentence ("make a backup, then restart the server"), or "get ready for game night". Null
    /// unless every part is understood.
    /// </summary>
    public static List<Act>? PlanFromWords(string text, ServerInstance s)
    {
        var said = Lead().Replace(Regex.Replace(Line(text, 600), @"[.!?]+$", "").Trim(), "");
        if (Regex.IsMatch(said, @"^(?:get (?:it |the server |everything )?ready|prepare(?: the server| everything)?|set (?:it |the server |everything )?up|start) (?:for )?(?:a |the |our |tonight's )?game ?night(?: tonight)?$|^game ?night$", RegexOptions.IgnoreCase))
            return [new("backup"), .. s.IsRunning ? [] : new Act[] { new("start") }, new("weather", null, "clear"), new("time", null, "day"),
                .. s.Players.Count > 0 ? new Act[] { new("say", null, "Game night is starting. Have fun!") } : []];
        var parts = Regex.Split(said, @"\s*(?:[,;]\s*(?:and\s+)?(?:then\s+)?|\s(?:and\s+)?then\s+|\sand\s+)", RegexOptions.IgnoreCase).Where(p => p.Trim().Length > 0).ToList();
        if (parts.Count is < 2 or > Chaos.MostSteps) return null;
        var acts = parts.Select(p => FromWords(p, s.Config.Name)).ToList();
        return acts.Any(a => a == null) ? null : acts!;
    }

    static string? Toggle(string words) => Squash(words) switch
    {
        "pvp" or "playerdamage" => "pvp",
        "whitelist" => "whitelist",
        "keepinventory" or "keepitems" => "keep_inventory",
        "mobgriefing" => "mob_griefing",
        "flight" or "flying" => "flight",
        _ => null,
    };

    /// <summary>Questions get words, not offers: small models reach for a tool whenever they have one.</summary>
    public static bool MayOffer(string text) => !Question().IsMatch(Lead().Replace(text.Trim(), ""));

    // ---------- the AI's side ----------

    /// <summary>The list in the form Ollama's models take.</summary>
    internal static JsonArray Tools() =>
    [
        new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = "offer",
                ["description"] = "Offer to do something on the user's server. Only when the user asks for it to be done, never for a question. The user confirms it first. For several things, call it once for each, in order.",
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["do"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Names.Select(n => (JsonNode)n)]), ["description"] = "What to do" },
                        ["name"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["description"] = $"For setting: one of {string.Join(", ", Settings.Select(x => x.Name))}. For kick, whitelist_add, give and teleport: the player. For add: the mod or plugin. For play: one of {string.Join(", ", Fun.All.Where(x => x.Start != null).Select(x => x.Id))}.",
                        },
                        ["value"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["description"] = "For setting: the new value (on or off, a number, or a word). memory: like 6 GB. sleep_after: minutes. backup_every: hours. restart_daily: like 05:00. say: the message. weather: clear, rain or thunder. time: day, noon, night or midnight. give: how many and what, like 16 torch. teleport: another player, or spawn. theme: its name. play: stop to end that game, else nothing. command: one Minecraft console command, only when nothing else on the list fits.",
                        },
                    },
                    ["required"] = new JsonArray("do"),
                },
            },
        },
    ];

    /// <summary>What the AI picked, or null when it picked nothing on the list.</summary>
    internal static Act? FromAi(JsonNode? message) => AllFromAi(message) is [var first, ..] ? first : null;

    /// <summary>Everything it picked, in order. One that isn't on the list spoils the whole plan: half of it could do harm.</summary>
    internal static List<Act> AllFromAi(JsonNode? message)
    {
        if (message?["tool_calls"] is not JsonArray calls) return [];
        var acts = calls.Take(Chaos.MostSteps + 1).Select(c => One((c as JsonObject)?["function"])).ToList();
        return acts.Any(a => a == null) ? [] : acts!;
    }

    static Act? One(JsonNode? function)
    {
        if (function is not JsonObject call) return null;
        var args = call["arguments"] as JsonObject ?? (call["arguments"] is JsonValue v && v.TryGetValue(out string? text) ? Json.ParseOrNull(text) as JsonObject : null);
        string? Get(string key) => args?[key] switch { JsonValue x when x.TryGetValue(out string? t) => t, JsonValue x => x.ToJsonString(), _ => null };
        // A model may put the action where the function's name goes.
        var act = Plain(Get("do")) is { Length: > 0 } d ? d : Plain((string?)call["name"]);
        return Names.Contains(act) ? new(act, Get("name"), Get("value")) : null;
    }

    // ---------- small readers ----------

    static string Plain(string? s) => (s ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
    static string Squash(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
    static string Line(string? s, int most) { var t = Regex.Replace(s ?? "", @"[\s\p{Cc}]+", " ").Trim(); return t.Length > most ? t[..most].TrimEnd() : t; }
    static bool? OnOff(string? v) => v?.ToLowerInvariant() switch { "on" or "true" or "yes" or "enabled" => true, "off" or "false" or "no" or "disabled" => false, _ => null };
    static int Whole(string? v, int min, int max, string why) =>
        Regex.Match(v ?? "", @"^\s*(\d{1,6})\b") is { Success: true } m && int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is var n && n >= min && n <= max ? n : throw No(why);
    static string Gb(int mb) => string.Create(CultureInfo.InvariantCulture, $"{mb / 1024.0:0.#} GB");

    /// <summary>"6 GB", "6144 MB", or a bare number: under 100 is gigabytes.</summary>
    internal static int? Megabytes(string? v)
    {
        if (Regex.Match(v ?? "", @"^\s*(\d{1,6}(?:\.\d+)?)\s*(g|m)?", RegexOptions.IgnoreCase) is not { Success: true } m) return null;
        var n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return (int)Math.Round(m.Groups[2].Value.ToLowerInvariant() switch { "g" => n * 1024, "m" => n, _ => n < 100 ? n * 1024 : n });
    }

    /// <summary>"5", "5 am", "17:30" as 05:00, 05:00, 17:30.</summary>
    internal static string? Clock(string? v)
    {
        if (Regex.Match(v ?? "", @"^\s*(\d{1,2})(?::(\d\d))?\s*(am|pm)?\s*$", RegexOptions.IgnoreCase) is not { Success: true } m) return null;
        int h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        if (m.Groups[3].Success)
        {
            if (h is < 1 or > 12) return null;
            h = h % 12 + (m.Groups[3].Value.StartsWith("p", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        }
        return h > 23 || min > 59 ? null : $"{h:00}:{min:00}";
    }

    /// <summary>Tests put their own PC here. Windows and HostPilot keep 2 GB, or a quarter of a small PC.</summary>
    internal static Func<long> TotalMemory = () => SystemInfo.Memory().totalMb;
    static int MostMemory() { var total = TotalMemory(); return (int)Math.Max(1024, total - Math.Min(2048, total / 4)); }

    [GeneratedRegex(@"^(?:(?:please|pls|hey|hi|ok|okay|now|just|can you|could you|would you|will you|i want you to|i need you to|i'd like you to|go ahead and)[, ]+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Lead();
    [GeneratedRegex(@"^(?:how|why|what|whats|what's|which|when|where|who|is|are|am|does|do|did|should|explain|tell me|help)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Question();
    [GeneratedRegex(@"/gamerule (?:minecraft:)?([A-Za-z0-9_]+) \[")]
    private static partial Regex RuleName();
    [GeneratedRegex("^[A-Za-z0-9]{8}$")]
    private static partial Regex ProjectId();
}

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// "A hardcore server with dungeons and voice chat for 6 friends", turned into a plan the host sees first. Common wishes
/// are understood without any AI; the free AI on this PC, when it's there, only turns the words left over into things to
/// look for. Every add-on is looked up on Modrinth for that Minecraft version and type: one that isn't there isn't in the
/// plan. The plan is a <see cref="SetupFile"/>, so making the server goes through the same checks as a friend's setup.
/// </summary>
public static partial class SayIt
{
    /// <param name="NotFound">Wishes with nothing on Modrinth for this type of server.</param>
    /// <param name="NotYet">Add-ons that exist, but not for this Minecraft version.</param>
    public sealed record Plan(SetupFile.Setup Setup, List<string> NotFound, List<string> NotYet);

    /// <summary>What somebody means by some words: a mod (and the plugin for Paper), or a data pack for any type.</summary>
    sealed record Wanted(string Says, string Name, string? Mod, string? Plugin = null, string? Pack = null, string? ForgeMod = null);

    static readonly Wanted[] Wants =
    [
        new(@"homes?\b|warps?\b|tpa\b|teleport(ing|s)?( to (each other|friends|my friends|players))?", "Homes and teleporting", "essential-commands", "essentialsx"),
        new(@"grave(stone)?s?\b|keep (my|our|your|their) (things|stuff|items)( when (i|we|you|they) die)?", "Graves", "universal-graves"),
        new(@"(more |new |better |beautiful |pretty |prettier |epic |nicer )+(biomes?|terrain|land(scapes?)?|worlds?|mountains)\b|terralith", "Terralith", null, Pack: "terralith"),
        new(@"(more |new |big |scary )*(dungeons?|taverns?)( and taverns)?\b|adventures?\b", "Dungeons and Taverns", null, Pack: "dungeons-and-taverns"),
        new(@"(more |new )*(structures?|ruins?)\b|(more |things |places )*to (explore|find)\b|exploration|exploring", "Structory", null, Pack: "structory"),
        new(@"(better|new|scary|scarier|more) nether|incendium", "Incendium", null, Pack: "incendium"),
        new(@"(better|new|more) end\b|nullscape", "Nullscape", null, Pack: "nullscape"),
        new(@"world ?edit|(big |fast )?building tools?|(big|huge) builds", "WorldEdit", "worldedit", "worldedit"),
        new(@"(simple |proximity )?voice( ?chat)?|proximity( chat)?|talk (to each other|by voice)", "Simple Voice Chat", "simple-voice-chat", "simple-voice-chat"),
        new(@"((live|web|online|browser|world|3d) )+map\b|map (of the world|in (the|a|my) browser)|blue ?map|dynmap", "BlueMap", "bluemap", "bluemap"),
        new(@"(land )?claim(s|ing)?( land)?\b|protect(ed|ion)?( for)?( land| builds?| bases?| houses?)*|(anti.?|no )?grief(ing|ers?)?( protection)?", "Land claims", "flan", "griefprevention"),
        new(@"ranks?\b|permissions?\b|luck ?perms", "LuckPerms", "luckperms", "luckperms"),
        new(@"(see |know )?who (broke|took|built|placed|stole)( (what|it|things))?|block log(ging)?|core ?protect", "Who broke what", "ledger", "coreprotect"),
        new(@"(whole )?trees? (fall|falling|chop|chopping|cut|cutting)( down)?( at once)?|falling trees?|(cut|chop)( down)? (whole )?trees?( at once)?|timber", "FallingTree", "fallingtree", "fallingtree"),
        new(@"vein ?min(er|ing)", "VeinMiner", "veinminer", "veinminer"),
        new(@"factor(y|ies)|machines?\b|automation|(the )?create mod|trains?\b|cogs?\b", "Create", "create-fabric", ForgeMod: "create"),
        new(@"cooking|(more |new )+(food|crops)|farmer'?s delight", "Farmer's Delight", "farmers-delight-refabricated", ForgeMod: "farmers-delight"),
        new(@"backpacks?", "Backpacks", "travelersbackpack"),
        new(@"way ?stones?", "Waystones", "waystones"),
        new(@"pok[eé]mon|cobblemon|pixelmon", "Cobblemon", "cobblemon"),
        new(@"(flyable )?(planes?|aircraft|airplanes?|airships?|flying machines?)\b", "Immersive Aircraft", "immersive-aircraft"),
    ];

    /// <summary>Settings people ask for, from the list a setup may carry.</summary>
    static readonly (string says, (string key, string value)[] set)[] Rules =
    [
        (@"hard ?core|one life( each)?", [("hardcore", "true"), ("difficulty", "hard")]),
        (@"creative( mode| building)?", [("gamemode", "creative"), ("force-gamemode", "true"), ("allow-flight", "true"), ("difficulty", "peaceful")]),
        (@"adventure mode", [("gamemode", "adventure")]),
        (@"(super ?|completely |totally )?flat( world| land)?", [("level-type", "minecraft:flat")]),
        (@"(large|big|huge) biomes", [("level-type", "minecraft:large_biomes")]),
        (@"amplified( world)?", [("level-type", "minecraft:amplified")]),
        (@"peaceful( mode)?|no (monsters?|mobs)", [("difficulty", "peaceful")]),
        (@"(on |in )?(easy|relaxed|chill|cozy|cosy|for (little |small |my )?kids)( mode| difficulty)?", [("difficulty", "easy")]),
        (@"(on |in )?(very |really |extra )?(hard|difficult|challenging)( mode| difficulty)?\b", [("difficulty", "hard")]),
        (@"(no|without|turn off|disable) (pvp|fighting)|(players |we |friends )?(can'?t|cannot) (hurt|hit|kill|fight) (each other|others|friends)", [("pvp", "false")]),
        (@"no nether|without the nether", [("allow-nether", "false")]),
        (@"no villagers?", [("spawn-npcs", "false")]),
        (@"no animals?", [("spawn-animals", "false")]),
        (@"no (structures?|villages?)", [("generate-structures", "false")]),
        (@"(see|look|view) (very |really )?far|far view|(big|long|high) (view|render) distance", [("view-distance", "16")]),
    ];

    static readonly (string says, string id)[] Games =
    [
        (@"death ?swap", "death-swap"), (@"man ?hunts?", "manhunt"), (@"item races?", "item-race"), (@"daily (rewards?|gifts?)", "daily"), (@"leader ?boards?|top list", "leaderboard"),
        (@"starter kits?|(first.?join|welcome) kits?", "starter-kit"), (@"welcome messages?", "welcome"), (@"(vote (for|to skip)|skip) (the )?(day|night)", "vote-day"),
        (@"playtime rewards?|rewards? for playing", "playtime"),
    ];

    [GeneratedRegex(@"\b(?:called|named|name it|call it)\s+[""“']?([\p{L}\p{N}][\p{L}\p{N} '’_-]{0,40}?)[""”']?(?=\s+(?:with|for|and|where|that|on|in|using)\b|[,.;!?""”\n]|$)", RegexOptions.IgnoreCase)] private static partial Regex Called();
    [GeneratedRegex(@"\b(?:minecraft |version |mc )*(1\.\d{1,2}(?:\.\d{1,2})?|2[5-9]\.\d(?:\.\d{1,2})?)\b", RegexOptions.IgnoreCase)] private static partial Regex Version();
    [GeneratedRegex(@"\b(?:for )?(?:up to |about |around |maybe |me and |us )*(\d{1,3})(?: of (?:us|my friends))?(?: ?(?:-|to) ?\d{1,3})?(?: (?:good |close |other ))?\s*(?:people|players?|friends?|persons?|kids|of us)\b", RegexOptions.IgnoreCase)] private static partial Regex People();
    [GeneratedRegex(@"\b(?:with |using )?(\d{1,2}) ?gb(?: (?:of )?(?:ram|memory))?\b", RegexOptions.IgnoreCase)] private static partial Regex Memory();
    [GeneratedRegex(@"[,;.!?\n""“”()]|\b(?:with|and|plus|but|for|where|that|also|or|so|then|add|include|including|using)\b", RegexOptions.IgnoreCase)] private static partial Regex Breaks();

    // Words that name nothing to look for.
    static readonly HashSet<string> Filler = [.. ("a an the some any mod mods modded plugin plugins datapack datapacks add-on add-ons addon addons server servers minecraft mc make makes create build set up setup start me us my our your want wants wanted " +
        "need needs like would i we you they he she please can could should will it its is are be on in of to at by have has had friend friends people players player play playing world worlds new nice good great cool fun really very super " +
        "normal regular simple basic survival multiplayer smp public private community together everyone each other kids family small big large little mode game games run runs running get got just only more most lots few many same this there " +
        "vanilla fabric forge neoforge paper purpur all kind kinds type best popular fast lag less no not without let do does im i'm id i'd lets let's one two").Split(' ')];

    sealed record Wish(string Name, string? Type, string? Minecraft, int Players, int RamMb, Dictionary<string, string> Settings, List<Wanted> Parts, List<string> Scripts, List<string> Rest);

    /// <summary>What the words say, without any AI. Rest is what's left that could be the name of something.</summary>
    static Wish Understand(string text)
    {
        var name = Called().Match(text) is { Success: true } c ? c.Groups[1].Value.Trim() : "";
        var t = Called().Replace(text, "\n");
        string? mc = null, type = null;
        t = Version().Replace(t, m => { mc ??= m.Groups[1].Value; return "\n"; });
        var players = 0;
        t = People().Replace(t, m => { players = Math.Clamp(Math.Max(players, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)), 1, 500); return "\n"; });
        var ram = 0;
        t = Memory().Replace(t, m => { ram = Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 1, 32) * 1024; return "\n"; });

        bool Take(string says)
        {
            var had = false;
            t = Regex.Replace(t, $@"(?<![\p{{L}}\p{{N}}])(?:{says})(?![\p{{L}}\p{{N}}])", _ => { had = true; return "\n"; }, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            return had;
        }
        var (settings, parts, scripts) = (new Dictionary<string, string>(), new List<Wanted>(), new List<string>());
        // Settings first: "no monsters" and "big biomes" aren't things to look for. The first one to say something wins.
        foreach (var (says, set) in Rules)
            if (Take(says)) foreach (var (key, value) in set) settings.TryAdd(key, value);
        foreach (var (says, id) in Games) if (Take(says)) scripts.Add(id);
        var plain = Take("no (mods|plugins)|without (mods|plugins)|(plain|pure) (vanilla|minecraft)|vanilla server");
        foreach (var w in Wants) if (Take(w.Says)) parts.Add(w);
        foreach (var id in new[] { "neoforge", "forge", "fabric", "purpur", "paper" }) if (type == null && Take(id)) type = id;
        if (type == null && plain) type = "vanilla";
        if (type == null && Regex.IsMatch(t, @"\bplugins?\b", RegexOptions.IgnoreCase)) type = "paper";

        var rest = new List<string>();
        foreach (var piece in Breaks().Split(t))
        {
            var words = piece.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            while (words.Count > 0 && Filler.Contains(words[0].ToLowerInvariant())) words.RemoveAt(0);
            while (words.Count > 0 && Filler.Contains(words[^1].ToLowerInvariant())) words.RemoveAt(words.Count - 1);
            var left = string.Join(' ', words);
            if (words.Count is > 0 and <= 4 && left.Length is > 2 and <= 40 && left.Any(char.IsLetter) && !rest.Contains(left, StringComparer.OrdinalIgnoreCase)) rest.Add(left);
        }
        return new(name, type, mc, players, ram, settings, parts, scripts, [.. rest.Take(6)]);
    }

    // ---------- what's on Modrinth ----------

    /// <summary>Every version of a project for these loaders, newest first, or null when there's no such project. Tests answer for Modrinth here.</summary>
    internal static Func<string, string[], CancellationToken, Task<JsonArray?>> Versions = async (project, loaders, ct) =>
    {
        try { return await Http.GetJsonAsync<JsonArray>($"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(project)}/version?include_changelog=false&loaders={Uri.EscapeDataString(JsonSerializer.Serialize(loaders))}", ct); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { return null; }
    };

    internal static Func<string, string, CancellationToken, Task<List<(string id, string title, string about)>>> Search = async (words, type, ct) =>
        (await Mods.SearchAsync(words, "", "mod", type, ct))?["hits"]?.AsArray()
            .Select(h => (id: (string?)h?["project_id"] ?? "", title: (string?)h?["title"] ?? "", about: (string?)h?["description"] ?? "")).Where(h => h.id != "").ToList() ?? [];

    internal static Func<string, CancellationToken, Task<List<string>>> Minecrafts = ServerTypes.VersionsAsync;

    /// <summary>Asks the free AI for things to look for; empty when it isn't set up. What it says is only ever searched for.</summary>
    internal static Func<string, CancellationToken, Task<string>> AskAi = (text, ct) => Assistant.WriteAsync("""
        Someone describes the Minecraft server they want. Answer with JSON only, nothing else:
        {"search": ["up to 5 short names of mods to look for"]}
        Use real, well-known Minecraft mods, or one or two plain words for what they want. Leave out anything you aren't sure they asked for.
        """, text, ct);

    static async Task<List<string>> FromAiAsync(string text, CancellationToken ct)
    {
        try
        {
            var said = await AskAi(text, ct);
            var (from, to) = (said.IndexOf('{'), said.LastIndexOf('}'));
            if (from < 0 || to < from || Json.ParseOrNull(said[from..(to + 1)]) is not JsonObject o || o["search"] is not JsonArray list) return [];
            return [.. list.Select(x => x is JsonValue v && v.TryGetValue<string>(out var w) ? Line(w, 40) : "").Where(w => w.Length > 2).Distinct(StringComparer.OrdinalIgnoreCase).Take(5)];
        }
        // Not set up, busy, or it answered with something else: the plan does without.
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or JsonException or IOException) { return []; }
    }

    const int MostAddons = 60;

    /// <summary>The whole plan. Nothing is made or downloaded.</summary>
    public static async Task<Plan> PlanAsync(string? text, CancellationToken ct = default)
    {
        text = Regex.Replace(text ?? "", @"[\p{Cc}\p{Cf}]+", " ").Trim();
        if (text.Length < 3) throw new InvalidOperationException("Say what you want to play first.");
        if (text.Length > 600) text = text[..600];
        var w = Understand(text);

        // Plugins when the wish is for a server with strangers on it, mods otherwise.
        var type = w.Type ?? (w.Players > 20 || (w.Parts.Count > 0 && w.Parts.Any(p => p.Name is "Land claims" or "LuckPerms" or "Who broke what") && w.Parts.All(p => p.Plugin != null || p.Pack != null)) ? "paper" : "fabric");
        var st = ServerTypes.Get(type);

        var look = new List<(string project, string name, bool pack)>();
        var notFound = new List<string>();
        foreach (var p in w.Parts)
        {
            var id = p.Pack ?? (st.HasPlugins ? p.Plugin : type is "forge" or "neoforge" ? p.ForgeMod ?? p.Mod : p.Mod);
            if (id == null || (p.Pack == null && st.AddonDir == null)) notFound.Add(p.Name);
            else look.Add((id, p.Name, p.Pack != null));
        }
        if (st.AddonDir != null && w.Rest.Count > 0)
        {
            // A name they said must be in the title. The AI's words may find something by what it does, since the host sees it first.
            foreach (var name in w.Rest)
                if ((await Search(name, type, ct)).FirstOrDefault(h => Squash(h.title).Contains(Squash(name)) && Squash(name).Length > 2) is { id: not null } hit) Found(hit);
                else notFound.Add(name);
            if (notFound.Intersect(w.Rest).Any())
                foreach (var name in await FromAiAsync(text, ct))
                    if ((await Search(name, type, ct)).FirstOrDefault(h => Squash(h.title + h.about).Contains(Squash(name))) is { id: not null } hit) Found(hit);
        }
        void Found((string id, string title, string about) h) { if (look.All(l => l.project != h.id)) look.Add((h.id, Line(h.title, 60), false)); }

        if (look.Count + w.Settings.Count + w.Scripts.Count + w.Players + w.RamMb == 0 && w.Type == null && w.Minecraft == null && w.Name == "" && !Regex.IsMatch(text, @"\b(server|survival|smp|world|minecraft)\b", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("I didn't find anything to build a server from in that. Try words like “hardcore with dungeons and voice chat for 6 friends”.");

        // The newest Minecraft that has every part, or the one they asked for.
        var all = await Task.WhenAll(look.Select(async l => (l.project, l.name, l.pack, versions: await Versions(l.project, l.pack ? ["datapack"] : st.ModrinthLoaders, ct))));
        notFound.AddRange(all.Where(a => a.versions is not { Count: > 0 }).Select(a => a.name));
        var there = all.Where(a => a.versions is { Count: > 0 }).ToList();
        var minecrafts = await Minecrafts(type, ct);
        if (w.Minecraft != null && !minecrafts.Contains(w.Minecraft)) throw new InvalidOperationException($"HostPilot can't make a {st.Name} server for Minecraft {w.Minecraft}. Leave the version out, or pick another.");
        var mc = w.Minecraft ?? Templates.Fit(minecrafts, there.Select(a => (a.name, (HashSet<string>?)a.versions!.OfType<JsonObject>().SelectMany(v => Strings(v["game_versions"])).ToHashSet()))).Best
            ?? throw new InvalidOperationException("Couldn't load the Minecraft versions. Is this PC online?");

        var (addons, packs, notYet, have) = (new List<string>(), new List<string>(), new List<string>(), new HashSet<string>());
        foreach (var a in there)
        {
            var loaders = a.pack ? ["datapack"] : st.ModrinthLoaders;
            var got = new List<(string project, string version)>();
            if (Pick(a.versions, loaders) is not { } first || !await AddAsync(first, 0)) { notYet.Add(a.name); continue; }
            foreach (var (project, version) in got) if (have.Add(project)) (a.pack ? packs : addons).Add(version);

            // A mod without what it needs would stop the server from starting, so it's all of it or nothing.
            async Task<bool> AddAsync(JsonObject v, int deep)
            {
                if ((string?)v["project_id"] is not { } project || (string?)v["id"] is not { } id) return false;
                if (have.Contains(project) || got.Any(g => g.project == project)) return true;
                if (deep > 5 || addons.Count + got.Count >= MostAddons) return false;
                got.Add((project, id));
                if (a.pack) return true; // packs only suggest
                foreach (var d in (v["dependencies"] as JsonArray)?.OfType<JsonObject>().Where(d => (string?)d["dependency_type"] == "required") ?? [])
                    if ((string?)d["project_id"] is { } dep && !have.Contains(dep) && got.All(g => g.project != dep) && (Pick(await Versions(dep, loaders, ct), loaders) is not { } needs || !await AddAsync(needs, deep + 1))) return false;
                return true;
            }
        }
        JsonObject? Pick(JsonArray? versions, string[] loaders) =>
            Modrinth.Best(new JsonArray([.. (versions ?? []).OfType<JsonObject>().Where(v => Strings(v["game_versions"]).Contains(mc)).Select(v => v.DeepClone())]), loaders);

        if (w.Players > 0) w.Settings["max-players"] = Math.Max(w.Players, 5).ToString(CultureInfo.InvariantCulture);
        w.Settings.TryAdd("difficulty", "normal");
        w.Settings.TryAdd("spawn-protection", type == "paper" && w.Players > 20 ? "16" : "0");
        var ram = w.RamMb > 0 ? w.RamMb : addons.Count + packs.Count > 12 || w.Players > 20 ? 8192 : packs.Count > 0 || addons.Count > 4 || w.Players > 10 ? 6144 : 4096;
        var title = w.Name != "" ? w.Name : w.Settings.ContainsKey("hardcore") ? "Hardcore" : w.Settings.GetValueOrDefault("gamemode") == "creative" ? "Creative building" : "Friends SMP";
        var scripts = w.Scripts.Select(id => ScriptTemplates.All.First(x => x.Id == id)).Select(x => new SetupFile.Script(x.Id + ".js", x.Code)).ToArray();
        // Read back like a friend's, so the plan can't hold anything a setup may not.
        var setup = SetupFile.Read(SetupFile.ToText(new(title, type, mc, null, ram, [.. addons.Distinct()], [.. packs.Distinct()], w.Settings, scripts)));
        return new(setup, [.. notFound.Distinct(StringComparer.OrdinalIgnoreCase)], notYet);
    }

    static IEnumerable<string> Strings(JsonNode? n) => (n as JsonArray)?.Select(x => (string?)x).OfType<string>() ?? [];
    static string Squash(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
    static string Line(string? s, int most) { var t = Regex.Replace(s ?? "", @"[\s\p{Cc}\p{Cf}]+", " ").Trim(); return t.Length > most ? t[..most].TrimEnd() : t; }
}

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// A server's setup as one small file, or the same thing as a code to paste: the server type, the Minecraft version, its
/// add-ons on Modrinth, game settings from a fixed list, and scripts the host picked. Never the world, players, addresses
/// or keys. Whoever gets one reads it as someone else's text: every part is checked, add-ons are looked up on Modrinth,
/// and it only ever makes a new server, with the scripts in it switched off.
/// </summary>
public static partial class SetupFile
{
    const int MaxText = 2 << 20, MaxAddons = 300, MaxPacks = 50, MaxScripts = 20, MaxScript = 64 * 1024;
    const string CodeStart = "HPSETUP1.";

    public sealed record Script(string File, string Code);

    /// <param name="Build">The exact NeoForge or Forge build; the other types take their newest.</param>
    /// <param name="Addons">Modrinth version ids: exactly the files the first server has.</param>
    public sealed record Setup(string Name, string Type, string Minecraft, string? Build, int RamMb, string[] Addons, string[] Packs,
        Dictionary<string, string> Settings, Script[] Scripts);

    // ---------- what may be in it ----------

    static readonly string[] YesNo = ["true", "false"];

    /// <summary>The only settings a setup carries, and what each may say. How players get in, addresses and passwords never do.</summary>
    static readonly Dictionary<string, Func<string, bool>> Allowed = new()
    {
        ["difficulty"] = OneOf("peaceful", "easy", "normal", "hard"),
        ["gamemode"] = OneOf("survival", "creative", "adventure", "spectator"),
        ["level-type"] = v => Regex.IsMatch(v, @"\A(minecraft:)?(default|normal|flat|large_?biomes|amplified)\z", RegexOptions.IgnoreCase),
        ["force-gamemode"] = OneOf(YesNo), ["hardcore"] = OneOf(YesNo), ["pvp"] = OneOf(YesNo), ["allow-flight"] = OneOf(YesNo),
        ["allow-nether"] = OneOf(YesNo), ["generate-structures"] = OneOf(YesNo),
        ["spawn-monsters"] = OneOf(YesNo), ["spawn-animals"] = OneOf(YesNo), ["spawn-npcs"] = OneOf(YesNo),
        ["max-players"] = Number(1, 500), ["view-distance"] = Number(3, 32), ["simulation-distance"] = Number(3, 32),
        ["spawn-protection"] = Number(0, 1000), ["player-idle-timeout"] = Number(0, 1440),
        ["entity-broadcast-range-percentage"] = Number(10, 1000),
    };

    static Func<string, bool> OneOf(params string[] values) => v => values.Contains(v);
    static Func<string, bool> Number(int min, int max) => v => v.Length is > 0 and < 6 && v.All(char.IsAsciiDigit) && int.Parse(v) >= min && int.Parse(v) <= max;

    // Modrinth's ids: eight letters and digits.
    [GeneratedRegex(@"\A[A-Za-z0-9]{8}\z")] private static partial Regex ModrinthId();
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9.+_-]{0,40}\z")] private static partial Regex VersionText();
    [GeneratedRegex(@"\A(con|prn|aux|nul|com\d|lpt\d)\.js\z", RegexOptions.IgnoreCase)] private static partial Regex WindowsName();
    [GeneratedRegex(@"HPSETUP1\.([A-Za-z0-9_-]{8,})")] private static partial Regex CodeText();

    // Things a script can hold that must not go to anyone else.
    [GeneratedRegex(@"\b\d{1,3}(\.\d{1,3}){3}\b|(?<![\w:])([0-9a-f]{1,4}:){3,7}[0-9a-f]{1,4}\b|\b[\w-]+(\.[\w-]+)*\.(joinmc\.link|ply\.gg|playit\.gg|ts\.net)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
    [GeneratedRegex(@"api/webhooks/|\b(?=\w*\d)(?=\w*[A-Za-z])[\w-]{24,}\b|\b(password|secret|token|api_?key)\b\s*[:=]\s*['""`][^'""`]{4,}", RegexOptions.IgnoreCase)]
    private static partial Regex Key();
    [GeneratedRegex(@"\bx['""]?\s*[:=]\s*-?\d+(\.\d+)?\s*[,;]\s*['""]?y['""]?\s*[:=]\s*-?\d+|(?<![\w.~^-])-?\d{1,8}(\.\d+)?[ ,]\s*-?\d{1,4}(\.\d+)?[ ,]\s*-?\d{1,8}(\.\d+)?(?![\w.])", RegexOptions.IgnoreCase)]
    private static partial Regex Place();

    /// <summary>Why a script can't go into a setup, or null. Better one too many than someone's address or base in a chat.</summary>
    internal static string? Private(string code)
    {
        if (code.Length > MaxScript) return "It's bigger than 64 KB, so it stays here.";
        if (Hidden(code)) return "It has hidden characters in it, so it stays here.";
        var lines = code.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (Address().IsMatch(lines[i])) return $"Line {i + 1} looks like it has an address in it, so it stays here.";
            if (Key().IsMatch(lines[i])) return $"Line {i + 1} looks like it has a key or password in it, so it stays here.";
            if (Place().IsMatch(lines[i])) return $"Line {i + 1} looks like it has a place in your world in it, so it stays here.";
        }
        return null;
    }

    /// <summary>Characters that make text look like something it isn't: it could hide what a script does from whoever reads it.</summary>
    static bool Hidden(string text) => text.Any(c => c is '\0' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\u200B' or '\uFEFF'
        || (char.IsControl(c) && c is not ('\n' or '\r' or '\t')));

    static string Plain(string? name)
    {
        var text = new string((name ?? "").Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
        return text.Length > 64 ? text[..64].Trim() : text;
    }

    // ---------- making one ----------

    public sealed record ScriptLook(string File, string? Stop);

    /// <summary>What a server's setup would hold. Left names what can't go along, because Modrinth doesn't have it.</summary>
    public sealed record Mine(Setup Setup, List<string> Addons, List<string> Left, List<ScriptLook> Scripts);

    /// <summary>Which Modrinth version each file is, by SHA-1. Tests answer for Modrinth here.</summary>
    internal static Func<string[], CancellationToken, Task<JsonObject>> Published = (sha1, ct) => Mods.PublishedFiles(sha1, ct);

    /// <summary>Puts a server's setup together. Without a list of scripts none go in.</summary>
    public static async Task<Mine> OfAsync(ServerInstance s, IReadOnlyCollection<string>? scripts = null, CancellationToken ct = default)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("Only Minecraft servers have a setup to share.");
        var c = s.Config;
        var type = ServerTypes.Find(c.Loader) ?? throw new InvalidOperationException("HostPilot doesn't know this server's type, so there's no setup to share.");
        var (left, names, ids, packIds) = (new List<string>(), new List<string>(), new List<string>(), new List<string>());

        // HostPilot adds its own mod to every server itself.
        var mods = Mods.List(s).Where(m => m.Enabled && !m.File.StartsWith("hostpilot-link-", StringComparison.OrdinalIgnoreCase)).ToList();
        var packs = Packs.List(s).Where(p => p.Enabled && p.File is not ("bukkit" or "paper")).ToList();
        var hashes = packs.Where(p => p.Size > 0).ToDictionary(p => p, p => Mods.Sha1(Path.Combine(s.WorldDir, "datapacks", p.File)));
        var found = mods.Count + hashes.Count == 0 ? [] : await Published([.. mods.Select(m => m.Sha1), .. hashes.Values], ct);
        string? Id(string? sha1) => sha1 != null && (string?)found[sha1]?["id"] is { } id && ModrinthId().IsMatch(id) ? id : null;
        foreach (var m in mods) Add(m.Name, Id(m.Sha1), ids, MaxAddons);
        foreach (var p in packs) Add(p.Name, Id(hashes.GetValueOrDefault(p)), packIds, MaxPacks);
        void Add(string name, string? id, List<string> to, int most)
        {
            if (id == null || to.Count >= most) { left.Add(name); return; }
            if (to.Contains(id)) return;
            to.Add(id);
            names.Add(name);
        }

        var props = PropertiesFile.Load(Path.Combine(s.Dir, "server.properties")).All();
        var settings = Allowed.Where(a => props.TryGetValue(a.Key, out var v) && a.Value(v)).ToDictionary(a => a.Key, a => props[a.Key]);

        var (looks, take) = (new List<ScriptLook>(), new List<Script>());
        if (Directory.Exists(s.Scripts.Dir))
            foreach (var path in Directory.GetFiles(s.Scripts.Dir, "*.js").Order())
            {
                var file = Path.GetFileName(path);
                if (new FileInfo(path).Length > 4 * MaxScript || !FileOk(file)) { looks.Add(new(file, "It's too big, or its name can't be used, so it stays here.")); continue; }
                var code = File.ReadAllText(path);
                var stop = Private(code);
                looks.Add(new(file, stop));
                if (scripts?.Contains(file, StringComparer.OrdinalIgnoreCase) != true) continue;
                if (stop != null) throw new InvalidOperationException($"{file} has something in it that must stay here. Take its tick away.");
                if (take.Count == MaxScripts) throw new InvalidOperationException($"A setup holds {MaxScripts} scripts at most.");
                take.Add(new(file, code));
            }
        var name = Plain(c.Name);
        if (name.Length == 0 || Private(name) != null) name = "Shared setup";
        return new(new(name, type.Id, c.McVersion, type.Id is "neoforge" or "forge" ? c.LoaderVersion : null, Ram(c.RamMb), [.. ids], [.. packIds], settings, [.. take]), names, left, looks);
    }

    static int Ram(int mb) => Math.Clamp(mb, 1024, 32768);

    static bool FileOk(string file) { try { return !WindowsName().IsMatch(ScriptHost.CheckName(file)); } catch (InvalidOperationException) { return false; } }

    static readonly JsonSerializerOptions Neat = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static JsonObject ToJson(Setup s)
    {
        var o = new JsonObject
        {
            ["hostpilotSetup"] = 1, ["name"] = s.Name, ["type"] = s.Type, ["minecraft"] = s.Minecraft, ["ramMb"] = s.RamMb,
            ["addons"] = JsonSerializer.SerializeToNode(s.Addons), ["packs"] = JsonSerializer.SerializeToNode(s.Packs),
            ["settings"] = JsonSerializer.SerializeToNode(s.Settings), ["scripts"] = JsonSerializer.SerializeToNode(s.Scripts, Json.Opts),
        };
        if (s.Build != null) o["build"] = s.Build;
        return o;
    }

    public static string ToText(Setup s) => ToJson(s).ToJsonString(Neat);

    /// <summary>The same setup, small enough for a chat when it has no big scripts in it.</summary>
    public static string ToCode(Setup s)
    {
        using var to = new MemoryStream();
        using (var z = new DeflateStream(to, CompressionLevel.SmallestSize, true)) z.Write(Encoding.UTF8.GetBytes(ToJson(s).ToJsonString()));
        return CodeStart + Convert.ToBase64String(to.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    // ---------- reading someone else's ----------

    static InvalidOperationException Bad(string why = "That isn't a HostPilot setup, or a part of it is missing.") => new(why);

    /// <summary>Reads a setup file, or a code anywhere in a pasted message. Throws with a plain reason; anything not on the lists above is dropped.</summary>
    public static Setup Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw Bad("Paste a setup code, or pick a setup file.");
        if (text.Length > MaxText) throw Bad("That's too big to be a setup.");
        if (CodeText().Match(text) is { Success: true } m && !text.TrimStart().StartsWith('{')) text = Unpack(m.Groups[1].Value);
        try
        {
            if (JsonNode.Parse(text.TrimStart('\uFEFF'), documentOptions: new() { MaxDepth = 6 }) is not JsonObject o || o["hostpilotSetup"] is not JsonValue v) throw Bad();
            if (!v.TryGetValue<int>(out var version) || version != 1) throw Bad("That setup was made by a newer HostPilot. Update HostPilot first.");
            var type = ServerTypes.Find((string?)o["type"]) ?? throw Bad("That setup is for a server type HostPilot doesn't know. Update HostPilot first.");
            var mc = (string?)o["minecraft"] ?? "";
            var build = (string?)o["build"];
            if (!VersionText().IsMatch(mc) || (build != null && !VersionText().IsMatch(build))) throw Bad("HostPilot can't read that setup's version number.");
            var scripts = new List<Script>();
            foreach (var x in List(o["scripts"], MaxScripts, "scripts"))
            {
                var (file, code) = ((string?)x?["file"] ?? "", (string?)x?["code"] ?? "");
                if (!FileOk(file) || scripts.Any(y => y.File.Equals(file, StringComparison.OrdinalIgnoreCase))) throw Bad("A script in that setup has a name HostPilot can't use.");
                if (code.Length > MaxScript || Hidden(code)) throw Bad($"{file} in that setup is too big, or has hidden characters in it. HostPilot won't use this setup.");
                scripts.Add(new(file, code));
            }
            var settings = (o["settings"] as JsonObject ?? []).Take(200)
                .Select(x => (x.Key, Value: x.Value is JsonValue j && j.TryGetValue<string>(out var t) ? t : ""))
                .Where(x => Allowed.TryGetValue(x.Key, out var fits) && fits(x.Value)).ToDictionary(x => x.Key, x => x.Value);
            var name = Plain((string?)o["name"]);
            var ram = o["ramMb"] is JsonValue r && r.TryGetValue<int>(out var mb) ? Ram(mb) : 4096;
            return new(name.Length == 0 ? "Shared setup" : name, type.Id, mc, type.Id is "neoforge" or "forge" ? build : null, ram,
                type.AddonDir == null ? [] : Ids(o["addons"], MaxAddons, "add-ons"), Ids(o["packs"], MaxPacks, "data packs"), settings, [.. scripts]);
        }
        // The JSON reader's own complaints: text where a list should be, the same name twice, a number for a word.
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException || (e is InvalidOperationException && e.Source == "System.Text.Json")) { throw Bad(); }
    }

    static JsonArray List(JsonNode? n, int most, string what) => n is not JsonArray a ? [] : a.Count <= most ? a : throw Bad($"That setup has too many {what} in it.");

    static string[] Ids(JsonNode? n, int most, string what)
    {
        var ids = List(n, most, what).Select(x => x is JsonValue v && v.TryGetValue<string>(out var t) ? t : "").Distinct().ToArray();
        return ids.All(ModrinthId().IsMatch) ? ids : throw Bad("That setup asks for an add-on that can't be on Modrinth. HostPilot won't use it.");
    }

    static string Unpack(string code)
    {
        try
        {
            code = code.Replace('-', '+').Replace('_', '/');
            using var z = new DeflateStream(new MemoryStream(Convert.FromBase64String(code.PadRight((code.Length + 3) / 4 * 4, '='))), CompressionMode.Decompress);
            var (buffer, got) = (new byte[MaxText + 1], 0); // a tiny code can unpack to gigabytes: never read more than a setup may be
            for (int n; got < buffer.Length && (n = z.Read(buffer, got, buffer.Length - got)) > 0;) got += n;
            return got > MaxText ? throw Bad("That's too big to be a setup.") : Encoding.UTF8.GetString(buffer, 0, got);
        }
        catch (Exception e) when (e is FormatException or InvalidDataException) { throw Bad("That code isn't whole. Copy all of it, or ask for the file."); }
    }

    // ---------- what's on Modrinth ----------

    /// <summary>One add-on as Modrinth describes it. None of it comes from the setup itself.</summary>
    /// <param name="Other">It was published for other Minecraft versions than this server's.</param>
    public sealed record Addon(string Id, string Title, string Version, string? About, bool Pack, bool Other)
    {
        internal JsonObject File { get; init; } = [];
    }

    /// <summary>Asks Modrinth about versions, then about their projects. Tests answer for Modrinth here.</summary>
    internal static Func<string, string[], CancellationToken, Task<JsonArray?>> Ask = (what, ids, ct) =>
        Http.GetJsonAsync<JsonArray>($"https://api.modrinth.com/v2/{what}?ids={Uri.EscapeDataString(JsonSerializer.Serialize(ids))}", ct);

    /// <summary>The add-ons that really are on Modrinth for this type of server, and how many aren't.</summary>
    public static async Task<(List<Addon> addons, int missing)> AddonsAsync(Setup s, CancellationToken ct = default)
    {
        string[] all = [.. s.Addons.Concat(s.Packs).Distinct()];
        var (versions, projects) = (new Dictionary<string, JsonObject>(), new Dictionary<string, JsonObject>());
        foreach (var some in all.Chunk(100)) Keep(await Ask("versions", some, ct), versions);
        foreach (var some in versions.Values.Select(v => (string?)v["project_id"]).OfType<string>().Distinct().Chunk(100)) Keep(await Ask("projects", some, ct), projects);
        var loaders = ServerTypes.Get(s.Type).ModrinthLoaders;
        var addons = new List<Addon>();
        foreach (var (id, pack) in s.Addons.Select(x => (x, false)).Concat(s.Packs.Select(x => (x, true))))
        {
            if (!versions.TryGetValue(id, out var v) || !projects.TryGetValue((string?)v["project_id"] ?? "", out var p)) continue;
            var file = (v["files"] as JsonArray)?.OfType<JsonObject>().OrderByDescending(f => (bool?)f["primary"] == true).FirstOrDefault();
            if ((string?)file?["filename"] is not { } name || !name.EndsWith(pack ? ".zip" : ".jar", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Strings(v["loaders"]).Intersect(pack ? ["datapack"] : loaders).Any()) continue; // for another type of server
            addons.Add(new(id, Plain((string?)p["title"]), Plain((string?)v["version_number"]), Short((string?)p["description"]), pack, !Strings(v["game_versions"]).Contains(s.Minecraft)) { File = v });
        }
        return (addons, s.Addons.Length + s.Packs.Length - addons.Count);

        static void Keep(JsonArray? from, Dictionary<string, JsonObject> to)
        {
            foreach (var x in from?.OfType<JsonObject>() ?? []) if ((string?)x["id"] is { } id) to[id] = x;
        }
        static IEnumerable<string> Strings(JsonNode? n) => (n as JsonArray)?.Select(x => (string?)x).OfType<string>() ?? [];
        static string? Short(string? t) => t == null ? null : t.Length > 160 ? t[..160].TrimEnd() + "…" : t;
    }

    // ---------- the new server ----------

    /// <summary>A request to make a server, with everything the setup decides taken from the setup and nothing else.</summary>
    public static CreateRequest Request(CreateRequest r, Setup s) =>
        r with { Loader = s.Type, McVersion = s.Minecraft, LoaderVersion = s.Build, Template = null, Optimize = r.Planned && r.Optimize };

    /// <summary>One of the scripts HostPilot comes with, unchanged.</summary>
    internal static bool Ours(Script x) => ScriptTemplates.All.Any(t => t.Id + ".js" == x.File && t.Code == x.Code);

    public static void Apply(Setup s, PropertiesFile props)
    {
        foreach (var (key, value) in s.Settings) props.Set(key, value);
    }

    /// <summary>Puts the add-ons and scripts into a server that was just made. What can't be had is skipped and named.</summary>
    /// <param name="planned">HostPilot put it together from the host's own words, so its own scripts may be on.</param>
    public static async Task FillAsync(ServerInstance s, Setup setup, IProgress<string> log, bool planned = false, CancellationToken ct = default)
    {
        var off = setup.Scripts.Where(x => !planned || !Ours(x)).Select(x => x.File).ToList();
        // Switched off before they're there, so nothing can run one in between.
        s.Config.DisabledScripts = [.. s.Config.DisabledScripts.Union(off, StringComparer.OrdinalIgnoreCase)];
        s.Config.Save(s.Dir);
        if (setup.Scripts.Length > 0) Directory.CreateDirectory(s.Scripts.Dir);
        foreach (var x in setup.Scripts) File.WriteAllText(Path.Combine(s.Scripts.Dir, x.File), x.Code);

        var (addons, missing) = await AddonsAsync(setup, ct);
        // The mods that make it run faster may have brought some along already.
        var there = Mods.List(s);
        var have = there.Count == 0 || addons.Count == 0 ? [] : (await Mods.LookupAsync(s, there, ct)).Select(kv => (string?)kv.Value?["projectId"]).OfType<string>().ToHashSet();
        foreach (var a in addons)
            try
            {
                if (!a.Pack && have.Contains((string?)a.File["project_id"] ?? "")) continue;
                log.Report($"Getting {a.Title} {a.Version}…");
                if (a.Pack) await Packs.InstallVersionAsync(s, a.File, log, ct);
                else
                {
                    Directory.CreateDirectory(Mods.ModsDir(s));
                    await Modrinth.InstallAsync(a.File, Mods.ModsDir(s), ct);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException or UnauthorizedAccessException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                log.Report($"Left out {a.Title}: {e.Message}");
            }
        if (missing > 0) log.Report($"Not on Modrinth for this server, so left out: {missing}.");
        if (off.Count > 0) log.Report("The setup's scripts are on the Scripts page, switched off. Read one before you switch it on.");
    }
}

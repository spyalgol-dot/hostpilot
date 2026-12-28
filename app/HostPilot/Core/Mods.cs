using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// A server's mods or plugins folder: what's installed (read from each jar's own description), what Modrinth knows about
/// each file (by hash), updates, installs with dependencies, and the pack friends need to join.
/// Removed or replaced jars are moved to the server's backup folder, never deleted.
/// </summary>
public static partial class Mods
{
    const string Api = "https://api.modrinth.com/v2";
    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public sealed record Installed(string File, bool Enabled, string? Id, string Name, string? Version, string Environment,
        long Size, string Sha1);

    internal static string ModsDir(ServerInstance s) => Path.Combine(s.Dir, ServerTypes.AddonDir(s.Config)
        ?? throw new InvalidOperationException("A Vanilla server takes no mods or plugins. Make a Fabric or Paper server for those."));

    public static List<Installed> List(ServerInstance s)
    {
        if (ServerTypes.AddonDir(s.Config) == null) return [];
        var dir = ModsDir(s);
        if (!Directory.Exists(dir)) return [];
        var plugins = ServerTypes.AddonDir(s.Config) == "plugins";
        var list = new List<Installed>();
        foreach (var f in Directory.GetFiles(dir).Where(f => f.EndsWith(".jar") || f.EndsWith(".jar.disabled")))
        {
            var (id, name, version, env) = About(f, plugins);
            list.Add(new Installed(Path.GetFileName(f), f.EndsWith(".jar"), id, name, version, env, new FileInfo(f).Length, Sha1(f)));
        }
        return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>What a jar says about itself; just its file name when it says nothing readable.</summary>
    static (string? id, string name, string? version, string env) About(string jar, bool plugins)
    {
        var name = Path.GetFileName(jar);
        try
        {
            using var zip = ZipFile.OpenRead(jar);
            // One jar can be a mod and a plugin at once (Chunky, spark): read the part this server uses.
            if ((plugins ? DescribePlugin(zip) : DescribeForge(zip)) is { } d) return (d.Id, d.Name, d.Version, "*");
            if (Text(zip, "fabric.mod.json") is { } text)
            {
                var json = JsonNode.Parse(text, documentOptions: Lenient);
                var id = (string?)json?["id"];
                return (id, (string?)json?["name"] ?? id ?? name, (string?)json?["version"],
                    json?["environment"]?.GetValueKind() == JsonValueKind.String ? (string)json["environment"]! : "*");
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or JsonException) { }
        return (null, name, null, "*");
    }

    internal sealed record Description(string? Id, string Name, string? Version);

    internal static string? Text(ZipArchive zip, string entry)
    {
        // No description is anywhere near this big; a jar that says otherwise isn't read.
        if (zip.GetEntry(entry) is not { } e || ItemPacks.Bytes(e, 4 << 20) is not { } data) return null;
        using var r = new StreamReader(new MemoryStream(data));
        return r.ReadToEnd();
    }

    /// <summary>A Paper, Spigot or Bukkit plugin's plugin.yml. Only its top-level name and version are needed.</summary>
    static Description? DescribePlugin(ZipArchive zip)
    {
        if ((Text(zip, "paper-plugin.yml") ?? Text(zip, "plugin.yml")) is not { } yml) return null;
        string? Value(string key) => Regex.Match(yml, $@"^{key}:[ \t]*(['""]?)(.+?)\1[ \t]*(?:#.*)?\r?$", RegexOptions.Multiline) is { Success: true } m ? m.Groups[2].Value : null;
        return Value("name") is { } name ? new(name.ToLowerInvariant(), name, Value("version")) : null;
    }

    /// <summary>A NeoForge or Forge mod's mods.toml: the first [[mods]] entry.</summary>
    static Description? DescribeForge(ZipArchive zip)
    {
        if ((Text(zip, "META-INF/neoforge.mods.toml") ?? Text(zip, "META-INF/mods.toml")) is not { } toml) return null;
        var at = toml.IndexOf("[[mods]]", StringComparison.Ordinal);
        if (at < 0) return null;
        string? Value(string key) => Regex.Match(toml[at..], $@"^\s*{key}\s*=\s*([""'])(.*?)\1", RegexOptions.Multiline) is { Success: true } m ? m.Groups[2].Value : null;
        if (Value("modId") is not { } id) return null;
        var version = Value("version");
        // "${file.jarVersion}" means: look in the jar's manifest.
        if (version?.Contains("${") == true)
            version = Regex.Match(Text(zip, "META-INF/MANIFEST.MF") ?? "", @"^Implementation-Version:\s*(\S+)", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : null;
        return new(id, Value("displayName") ?? id, version);
    }

    /// <summary>A mod jar's id, name and the picture it names for itself (a path inside it), for item pictures.</summary>
    internal static (string? id, string? name, string? icon) Describe(ZipArchive zip)
    {
        try
        {
            if (DescribeForge(zip) is { } d)
            {
                var toml = Text(zip, "META-INF/neoforge.mods.toml") ?? Text(zip, "META-INF/mods.toml") ?? "";
                return (d.Id, d.Name, Regex.Match(toml, @"^\s*logoFile\s*=\s*([""'])(.*?)\1", RegexOptions.Multiline) is { Success: true } m ? m.Groups[2].Value : null);
            }
            if ((Text(zip, "fabric.mod.json") ?? Text(zip, "quilt.mod.json")) is not { } text) return default;
            var json = JsonNode.Parse(text, documentOptions: Lenient) as JsonObject;
            var about = json?["quilt_loader"] is JsonObject q ? q["metadata"] as JsonObject : json;
            var id = json?["quilt_loader"]?["id"] ?? json?["id"];
            // One path, or one for each size.
            var icon = about?["icon"] is JsonObject sizes ? sizes.LastOrDefault().Value : about?["icon"];
            return ((string?)id, (string?)about?["name"] ?? (string?)id, icon is JsonValue v && v.TryGetValue(out string? path) ? path : null);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or InvalidOperationException or ArgumentException) { return default; }
    }

    internal static string Sha1(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA1.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>Modrinth facts per installed file: project, whether a newer version exists, which side it runs on.</summary>
    public static async Task<JsonObject> LookupAsync(ServerInstance s, List<Installed> mods, CancellationToken ct = default)
    {
        var result = new JsonObject();
        if (mods.Count == 0) return result;
        var (current, latest) = await VersionsOfAsync(s, mods, s.Config.McVersion, ct);
        var projectIds = current.Select(kv => (string?)kv.Value?["project_id"]).OfType<string>().Where(id => !Hangar.Is(id)).Distinct().ToList();
        var projects = new Dictionary<string, JsonNode>();
        if (projectIds.Count > 0)
        {
            var ids = Uri.EscapeDataString(JsonSerializer.Serialize(projectIds));
            foreach (var p in (await Http.GetJsonAsync<JsonArray>($"{Api}/projects?ids={ids}", ct))?.OfType<JsonObject>() ?? [])
                projects[(string)p["id"]!] = p;
        }
        foreach (var m in mods)
        {
            if (current[m.Sha1] is not JsonObject v) continue;
            var pid = (string)v["project_id"]!;
            var p = projects.GetValueOrDefault(pid);
            var newer = latest[m.Sha1] is JsonObject l && (string?)l["id"] != (string?)v["id"]
                        // a plugin's Paper and Spigot files of one release aren't an update to each other
                        && (string?)l["version_number"] != (string?)v["version_number"] ? l : null;
            result[m.File] = new JsonObject
            {
                ["projectId"] = pid,
                ["source"] = Hangar.Is(pid) ? "Hangar" : "Modrinth",
                ["slug"] = (string?)p?["slug"],
                ["icon"] = (string?)p?["icon_url"],
                ["clientSide"] = (string?)p?["client_side"],
                ["serverSide"] = (string?)p?["server_side"],
                ["update"] = (string?)newer?["version_number"],
                ["updateId"] = (string?)newer?["id"],
            };
        }
        return result;
    }

    /// <summary>For each file (by SHA-1) the Modrinth version it is, and the newest one for this Minecraft version.</summary>
    internal static async Task<(JsonObject current, JsonObject latest)> VersionsOfAsync(ServerInstance s, List<Installed> mods, string mc, CancellationToken ct)
    {
        var hashes = Strings(mods.Select(m => m.Sha1));
        var current = await PostAsync("/version_files", new JsonObject { ["hashes"] = hashes.DeepClone(), ["algorithm"] = "sha1" }, ct);
        var latest = await PostAsync("/version_files/update", new JsonObject
        {
            ["hashes"] = hashes.DeepClone(), ["algorithm"] = "sha1",
            ["loaders"] = Strings(ServerTypes.Loaders(s.Config)), ["game_versions"] = new JsonArray(mc),
        }, ct);
        if (ServerTypes.AddonDir(s.Config) == "plugins") await Hangar.AddVersionsAsync(mods.Select(m => m.Sha1), mc, current, latest, ct);
        return (current, latest);
    }

    static JsonArray Strings(IEnumerable<string> list) => new(list.Select(x => (JsonNode)x).ToArray());

    static async Task<JsonObject> PostAsync(string path, JsonObject body, CancellationToken ct)
    {
        using var res = await Http.Client.PostAsync(Api + path,
            new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
        res.EnsureSuccessStatusCode();
        return Json.ParseOrNull(await res.Content.ReadAsStringAsync(ct)) as JsonObject ?? [];
    }

    /// <summary>Modrinth's filters: inside one list any may match, and every list has to.</summary>
    internal static List<string[]> Facets(string mc, string type, string loader)
    {
        if (type is "datapack" or "resourcepack")
        {
            List<string[]> packs = [type == "datapack" ? ["categories:datapack"] : ["project_type:resourcepack"]];
            if (mc.Length > 0) packs.Add([$"versions:{mc}"]);
            return packs;
        }
        var plugins = ServerTypes.Find(loader)?.HasPlugins == true;
        var loaders = type == "modpack" ? ["fabric", "neoforge", "forge"] : ServerTypes.Loaders(new ServerConfig { Loader = loader });
        // Modrinth lists plugins as mods too; "plugin" is asked for as well in case that changes.
        var facets = new List<string[]> { loaders.Select(l => $"categories:{l}").ToArray(), plugins ? ["project_type:mod", "project_type:plugin"] : [$"project_type:{type}"] };
        if (mc.Length > 0) facets.Add([$"versions:{mc}"]);
        if (type == "mod") facets.Add(["server_side:required", "server_side:optional"]);
        return facets;
    }

    public static async Task<JsonNode?> SearchAsync(string query, string mc, string type, string loader = "fabric", CancellationToken ct = default)
    {
        var facets = Facets(mc, type, loader);
        var url = $"{Api}/search?limit=30&index=relevance&query={Uri.EscapeDataString(query)}&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}";
        return await Http.GetJsonAsync<JsonNode>(url, ct);
    }

    // A project or version id says which site it's from: Hangar's start with "hangar:".
    internal static Task<JsonObject?> LatestAsync(string project, string mc, string[] loaders, CancellationToken ct) =>
        Hangar.Is(project) ? Hangar.LatestAsync(project, mc, ct) : Modrinth.LatestVersionAsync(project, mc, loaders, ct);
    internal static Task<JsonObject> VersionAsync(string id, CancellationToken ct) => Hangar.Is(id) ? Hangar.VersionAsync(id, ct) : Modrinth.VersionAsync(id, ct);
    internal static Task<string> DownloadAsync(JsonObject version, string dir, CancellationToken ct) =>
        Hangar.Is((string?)version["project_id"]) ? Hangar.InstallAsync(version, dir, ct) : Modrinth.InstallAsync(version, dir, ct);

    /// <summary>Installs the newest fitting version of a project and, recursively, its required dependencies.</summary>
    public static async Task InstallAsync(ServerInstance s, string project, IProgress<string> log, CancellationToken ct = default)
    {
        var installed = List(s);
        var names = installed.SelectMany(m => new[] { m.Name, m.Id }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var have = (await LookupAsync(s, installed, ct)).Select(kv => (string?)kv.Value?["projectId"]).OfType<string>().ToHashSet();
        var loaders = ServerTypes.Loaders(s.Config);
        Directory.CreateDirectory(ModsDir(s)); // an imported server may not have the folder yet
        var queue = new Queue<string>([project]);
        var seen = new HashSet<string>();
        // Everything is found before anything is downloaded: a mod without what it needs would stop the server from starting.
        var get = new List<JsonObject>();
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            if (!seen.Add(p)) continue;
            if (Hangar.Is(p) && names.Contains(Hangar.Slug(p))) // the same plugin, perhaps from Modrinth
            {
                if (p != project) continue;
                throw new InvalidOperationException("That's already installed.");
            }
            JsonObject? v;
            try { v = await LatestAsync(p, s.Config.McVersion, loaders, ct); }
            catch (HttpRequestException e) when (Hangar.Is(p) && p != project && e.StatusCode == System.Net.HttpStatusCode.NotFound) { v = null; }
            if (v == null && Hangar.Is(p) && p != project)
            {
                log.Report($"It also needs {Hangar.Slug(p)}, which isn't on Hangar for {s.Config.McVersion}. Look for it on Modrinth or its maker's site.");
                continue;
            }
            if (v == null) throw new InvalidOperationException($"{(Hangar.Is(p) ? Hangar.Slug(p) : p)} has no {ServerTypes.Find(s.Config.Loader)?.Name ?? s.Config.Loader} {s.Config.McVersion} version on {(Hangar.Is(p) ? "Hangar" : "Modrinth")}.");
            var pid = (string)v["project_id"]!;
            if (have.Contains(pid))
            {
                if (p != project) continue; // dependency already there
                throw new InvalidOperationException("That's already installed.");
            }
            have.Add(pid);
            get.Add(v);
            foreach (var d in v["dependencies"]?.AsArray().OfType<JsonObject>() ?? [])
                if ((string?)d["dependency_type"] == "required" && (string?)d["project_id"] is { } dep)
                    queue.Enqueue(dep);
        }
        get.Reverse(); // what a mod needs goes in before the mod
        foreach (var v in get) log.Report($"Installed {await DownloadAsync(v, ModsDir(s), ct)}.");
    }

    public static async Task UpdateAsync(ServerInstance s, string file, CancellationToken ct = default)
    {
        var mod = List(s).FirstOrDefault(m => m.File == file) ?? throw new InvalidOperationException("No such mod.");
        var info = (await LookupAsync(s, [mod], ct))[file] ?? throw new InvalidOperationException("No site HostPilot knows has that file, so there's no update to get.");
        if ((string?)info["updateId"] is not { } updateId) throw new InvalidOperationException("It's already the newest version.");
        var update = await VersionAsync(updateId, ct);
        var kept = Retire(s, file);
        try
        {
            var got = await DownloadAsync(update, ModsDir(s), ct);
            if (!mod.Enabled) SetEnabled(s, got, false); // it was switched off, and stays so
        }
        catch
        {
            // The download failed: put the old one back, or the server would start without it.
            File.Copy(kept, Path.Combine(ModsDir(s), file), true);
            throw;
        }
    }

    /// <summary>
    /// Downloads exactly these mod files (by SHA-1) from Modrinth, in place of other versions of the same mods.
    /// Returns the ones Modrinth doesn't have. The names come from Modrinth, never from whoever listed the files.
    /// </summary>
    public static async Task<List<string>> InstallExactAsync(ServerInstance s, List<string> sha1, IProgress<string> log, CancellationToken ct = default)
    {
        if (sha1.Count == 0) return [];
        var found = await PostAsync("/version_files", new JsonObject { ["hashes"] = Strings(sha1.ToArray()), ["algorithm"] = "sha1" }, ct);
        var left = new List<string>();
        Directory.CreateDirectory(ModsDir(s));
        foreach (var hash in sha1)
        {
            var file = (found[hash]?["files"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(f => (string?)f["hashes"]?["sha1"] == hash);
            if (file == null || Path.GetFileName((string?)file["filename"] ?? "") is not { Length: > 0 } name || !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                left.Add(hash);
                continue;
            }
            log.Report($"Getting {name}…");
            var temp = Path.Combine(ModsDir(s), $"{hash}.getting"); // not a .jar until it's whole
            await Http.DownloadAsync((string)file["url"]!, temp, hash, null, ct);
            var id = About(temp, ServerTypes.AddonDir(s.Config) == "plugins").id;
            foreach (var old in List(s).Where(m => m.File == name || m.File == name + ".disabled" || (id != null && m.Id == id)).ToList()) Retire(s, old.File);
            Files.MoveOver(temp, Path.Combine(ModsDir(s), name));
        }
        return left;
    }

    /// <summary>Which of these files (by SHA-512) were published on Modrinth.</summary>
    internal static async Task<HashSet<string>> PublishedAsync(List<string> sha512, CancellationToken ct = default)
    {
        var found = await PostAsync("/version_files", new JsonObject { ["hashes"] = Strings(sha512.ToArray()), ["algorithm"] = "sha512" }, ct);
        return sha512.Where(h => found[h] is JsonObject).ToHashSet();
    }

    /// <summary>Moves a jar out of the server into its backups, so removing is undoable. Returns where it went.</summary>
    public static string Retire(ServerInstance s, string file)
    {
        var src = SafeFile(s, file);
        var dest = Path.Combine(Paths.Backups, s.Id, "removed-mods");
        Directory.CreateDirectory(dest);
        var kept = Path.Combine(dest, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Path.GetFileName(src)}");
        Files.MoveOver(src, kept);
        return kept;
    }

    public static void SetEnabled(ServerInstance s, string file, bool enabled)
    {
        var src = SafeFile(s, file);
        var dest = enabled ? src.EndsWith(".disabled") ? src[..^".disabled".Length] : src
                           : src.EndsWith(".disabled") ? src : src + ".disabled";
        if (dest != src) Files.Move(src, dest);
    }

    static string SafeFile(ServerInstance s, string file)
    {
        if (Path.GetFileName(file) != file) throw new InvalidOperationException("Bad file name.");
        var path = Path.Combine(ModsDir(s), file);
        return File.Exists(path) ? path : throw new InvalidOperationException("No such mod file.");
    }

    // ---------- modpacks ----------

    /// <summary>Makes a new server from a Modrinth .mrpack (Fabric, NeoForge or Forge): server-side files, then overrides.</summary>
    public static async Task<string> InstallPackAsync(string mrpack, string name, int ramMb, int port, bool cracked, IProgress<string> log, CancellationToken ct = default)
    {
        using var zip = OpenPack(mrpack);
        var index = JsonNode.Parse(zip.GetEntry("modrinth.index.json")?.Open() ?? throw new InvalidOperationException("Not a Modrinth pack (no modrinth.index.json)."))!;
        var deps = index["dependencies"] as JsonObject ?? throw new InvalidOperationException("The pack doesn't say its Minecraft version.");
        var mc = (string?)deps["minecraft"] ?? throw new InvalidOperationException("The pack doesn't say its Minecraft version.");
        var (type, build) = ServerTypes.ForPack(deps);

        var dir = await Creator.CreateMinecraftAsync(new CreateRequest(name, mc, ramMb, port, cracked, true, Optimize: false, type, build), log, ct);
        try
        {
            await FillFromPackAsync(zip, index, dir, port, cracked, log, ct);
            File.Copy(mrpack, Path.Combine(dir, "modpack.mrpack"), true); // friends import this same file
        }
        catch
        {
            // Half a pack isn't a server: a retry would otherwise leave a broken folder behind each time.
            Files.TryDeleteFolder(dir);
            throw;
        }
        return dir;
    }

    static ZipArchive OpenPack(string file)
    {
        try { return ZipFile.OpenRead(file); }
        catch (InvalidDataException) { throw new InvalidOperationException("That isn't a modpack file, or it didn't arrive whole."); }
    }

    static async Task FillFromPackAsync(ZipArchive zip, JsonNode index, string dir, int port, bool cracked, IProgress<string> log, CancellationToken ct)
    {
        var files = (index["files"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(f => (string?)f["env"]?["server"] != "unsupported").ToList();
        var done = 0;
        foreach (var f in files)
        {
            var rel = (string)f["path"]!;
            var dest = Path.GetFullPath(Path.Combine(dir, rel));
            if (!dest.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar)) continue; // path escapes the server folder
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await DownloadAnyAsync(f["downloads"]!.AsArray().Select(u => (string?)u).OfType<string>().ToList(), dest, (string?)f["hashes"]?["sha1"], ct);
            log.Report($"  {++done}/{files.Count} {Path.GetFileName(rel)}");
        }
        foreach (var prefix in new[] { "overrides/", "server-overrides/" })
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(prefix) && !e.FullName.EndsWith('/')))
        {
            var dest = Path.GetFullPath(Path.Combine(dir, e.FullName[prefix.Length..]));
            if (!dest.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
        }
        KeepHostSettings(Path.Combine(dir, "server.properties"), port, cracked);
        log.Report($"Installed {files.Count} files from the pack.");
    }

    /// <summary>
    /// A pack can bring its own server.properties (a skyblock pack needs its world type). The host's own choices stay on
    /// top: the port, who may join, and never a console password the pack's author knows.
    /// </summary>
    internal static void KeepHostSettings(string path, int port, bool cracked)
    {
        var props = PropertiesFile.Load(path);
        props.Set("server-port", port.ToString());
        props.Set("online-mode", cracked ? "false" : "true");
        props.Set("enforce-secure-profile", cracked ? "false" : "true");
        props.Set("white-list", "false");
        props.Set("rcon.password", ""); // empty: HostPilot makes a random one before the first start
        props.Save(path);
    }

    /// <summary>Packs can list several addresses for one file; the next is tried when one is down.</summary>
    static async Task DownloadAnyAsync(List<string> urls, string dest, string? sha1, CancellationToken ct)
    {
        for (var i = 0; ; i++)
            try
            {
                await Http.DownloadAsync(urls.ElementAtOrDefault(i) ?? throw new InvalidOperationException($"The pack has no address for {Path.GetFileName(dest)}."), dest, sha1, null, ct);
                return;
            }
            catch (Exception e) when (i + 1 < urls.Count && (e is HttpRequestException or InvalidOperationException)) { }
    }

    public static async Task<string> DownloadPackAsync(string project, string mc, CancellationToken ct = default)
    {
        var v = await Modrinth.LatestVersionAsync(project, mc, ["fabric", "neoforge", "forge"], ct)
                ?? throw new InvalidOperationException("That modpack has no Fabric, NeoForge or Forge version.");
        var file = v["files"]!.AsArray().OfType<JsonObject>().First(f => ((string)f["filename"]!).EndsWith(".mrpack"));
        var dest = Path.Combine(Paths.Cache, "packs", (string)file["filename"]!);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        await Http.DownloadAsync((string)file["url"]!, dest, (string?)file["hashes"]?["sha1"], null, ct);
        return dest;
    }

    // ---------- what friends need ----------

    /// <summary>Mods that only run on the server, or that let friends without them in.</summary>
    static readonly string[] FriendsCanSkip = ["hostpilot-link", "fabric-api", "fabric-language-kotlin", "voicechat", ModSync.Id];

    /// <summary>
    /// Whether friends must install mods to join. Modrinth says which side a mod runs on; without an answer (offline, or a
    /// mod it doesn't know) the jar's own word counts, and one that says nothing counts as needed.
    /// </summary>
    public static async Task<bool> FriendsNeedModsAsync(ServerInstance s, CancellationToken ct = default)
    {
        if (ServerTypes.AddonDir(s.Config) != "mods") return false;
        var mods = List(s).Where(m => m.Enabled && !FriendsCanSkip.Contains(m.Id) && m.Environment != "server").ToList();
        if (mods.Count == 0) return false;
        JsonObject info;
        try { info = await ModrinthFacts(s, mods, ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException && !ct.IsCancellationRequested) { return true; }
        return mods.Any(m => (string?)info[m.File]?["clientSide"] is not ("optional" or "unsupported"));
    }

    /// <summary>LookupAsync; tests answer for Modrinth.</summary>
    internal static Func<ServerInstance, List<Installed>, CancellationToken, Task<JsonObject>> ModrinthFacts = LookupAsync;

    /// <summary>
    /// The files friends need to join: a .mrpack with every client-side mod the server has now, plus a mods.zip with the
    /// same jars for launchers like TLauncher. A server that came from a modpack keeps that pack's settings and
    /// client-only mods in it.
    /// </summary>
    public static async Task<string> FriendPackAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default) => (await PackForFriendsAsync(s, log, null, false, ct)).Dir;

    /// <param name="Mods">What's in it, by name; FromHost is a file Modrinth doesn't have, so it comes from this PC.</param>
    public sealed record FriendPack(string Dir, string File, List<(string Name, bool FromHost)> Mods);

    /// <param name="entry">The server's name and address, for the list of servers in the friend's game.</param>
    /// <param name="onlySync">Just AutoModpack, which brings the other mods by itself.</param>
    public static async Task<FriendPack> PackForFriendsAsync(ServerInstance s, IProgress<string> log, (string name, string address)? entry, bool onlySync, CancellationToken ct = default)
    {
        if (ServerTypes.AddonDir(s.Config) != "mods")
            throw new InvalidOperationException("Friends don't need anything for this server: they join with plain Minecraft.");
        var outDir = Path.Combine(Paths.Root, "friend-packs", s.Id);
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        Directory.CreateDirectory(outDir);

        var (mods, client, current) = await ForFriendsAsync(s, onlySync, ct);
        using (var zip = ZipFile.Open(Path.Combine(outDir, "mods.zip"), ZipArchiveMode.Create))
            foreach (var m in client) zip.CreateEntryFromFile(Path.Combine(ModsDir(s), m.File), m.File);

        var original = Path.Combine(s.Dir, "modpack.mrpack");
        var file = Path.Combine(outDir, $"{s.Id}.mrpack");
        var inside = WritePack(s, file, !onlySync && File.Exists(original) ? original : null, mods, client, current, entry, log);
        log.Report($"{client.Count} client mods packed.");
        return new(outDir, file, inside);
    }

    /// <summary>The server's mods, those of them friends need too, and what Modrinth knows about each file.</summary>
    static async Task<(List<Installed> mods, List<Installed> client, JsonObject current)> ForFriendsAsync(ServerInstance s, bool onlySync, CancellationToken ct)
    {
        var mods = List(s).Where(m => m.Enabled && (!onlySync || m.Id == ModSync.Id)).ToList();
        var info = onlySync ? [] : await ModrinthFacts(s, mods, ct);
        var current = mods.Count == 0 ? [] : await PublishedFiles(mods.Select(m => m.Sha1).ToArray(), ct);
        var client = mods.Where(m =>
                info[m.File] is JsonObject i ? (string?)i["clientSide"] != "unsupported" : m.Environment != "server")
            .Where(m => m.Id != "hostpilot-link") // server-only
            .ToList();
        return (mods, client, current);
    }

    /// <summary>
    /// The same pack as a few letters per mod, for a link: the friend's browser gets the list from Modrinth and makes the
    /// file itself. Null when that can't work: a mod Modrinth doesn't have, a modpack with files of its own, or too many mods.
    /// </summary>
    public static async Task<Invite.GameFile?> FileInLinkAsync(ServerInstance s, bool onlySync, CancellationToken ct = default)
    {
        if (ServerTypes.AddonDir(s.Config) != "mods" || s.Config.LoaderVersion is not { Length: > 0 } build || (!onlySync && File.Exists(Path.Combine(s.Dir, "modpack.mrpack")))) return null;
        var (_, client, current) = await ForFriendsAsync(s, onlySync, ct);
        var ids = client.Select(m => current[m.Sha1] is JsonObject v && MainFile(v) == m.Sha1 && (string?)v["id"] is { } id && VersionId().IsMatch(id) ? id : null).ToList();
        return ids.Count is 0 or > Invite.GameFile.Most || ids.Contains(null) ? null : new(LoaderKey(s), build, ids!);
    }

    /// <summary>A version can have more files than its own; the page takes the one Modrinth calls primary.</summary>
    static string? MainFile(JsonObject version)
    {
        var files = (version["files"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        return (string?)(files.FirstOrDefault(f => (bool?)f["primary"] == true) ?? files.FirstOrDefault())?["hashes"]?["sha1"];
    }

    [GeneratedRegex("^[A-Za-z0-9]{8}$")] private static partial Regex VersionId();

    /// <summary>What a .mrpack calls the server's loader.</summary>
    static string LoaderKey(ServerInstance s) => ServerTypes.Find(s.Config.Loader)?.Id switch { "neoforge" => "neoforge", "forge" => "forge", _ => "fabric-loader" };

    /// <summary>Minecraft's own list of servers (servers.dat), with this one in it.</summary>
    internal static byte[] ServerList(string name, string address) =>
        Nbt.Map(("servers", Nbt.List([Nbt.Map(("name", Nbt.Str(name)), ("ip", Nbt.Str(address)))]))).ToPlain();

    /// <summary>Modrinth's version for each file it knows (by SHA-1); tests answer for it.</summary>
    internal static Func<string[], CancellationToken, Task<JsonObject>> PublishedFiles = (sha1, ct) =>
        PostAsync("/version_files", new JsonObject { ["hashes"] = Strings(sha1), ["algorithm"] = "sha1" }, ct);

    static List<(string Name, bool FromHost)> WritePack(ServerInstance s, string dest, string? original, List<Installed> mods, List<Installed> client, JsonObject current,
        (string name, string address)? server, IProgress<string> log)
    {
        var files = new JsonArray();
        var listed = new HashSet<string>(); // SHA-1 of what's in the pack already
        var here = mods.Select(m => m.Sha1).ToHashSet();
        using var from = original == null ? null : ZipFile.OpenRead(original);
        var was = from?.GetEntry("modrinth.index.json") is { } entry && Read(entry) is { } text ? Json.ParseOrNull(text) as JsonObject : null;
        // Mods only friends have were made for the pack's own Minecraft version.
        var sameVersion = (string?)was?["dependencies"]?["minecraft"] == s.Config.McVersion;
        var left = 0;
        foreach (var f in (was?["files"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var mod = ((string?)f["path"])?.StartsWith("mods/", StringComparison.Ordinal) == true;
            var sha = (string?)f["hashes"]?["sha1"] ?? "";
            var clientOnly = (string?)f["env"]?["server"] == "unsupported";
            if (mod && !(clientOnly ? sameVersion : here.Contains(sha))) { if (clientOnly) left++; continue; }
            files.Add(f.DeepClone());
            listed.Add(sha);
        }
        if (left > 0) log.Report($"Left out {left} mods that only friends had: they were for Minecraft {(string?)was?["dependencies"]?["minecraft"]}.");
        foreach (var m in client)
        {
            if (current[m.Sha1] is not JsonObject v || !listed.Add(m.Sha1)) continue;
            var f = v["files"]!.AsArray().OfType<JsonObject>().First(x => (string?)x["hashes"]?["sha1"] == m.Sha1);
            files.Add(new JsonObject
            {
                ["path"] = $"mods/{m.File}",
                ["hashes"] = new JsonObject { ["sha1"] = m.Sha1, ["sha512"] = (string?)f["hashes"]?["sha512"] },
                ["env"] = new JsonObject { ["client"] = "required", ["server"] = "required" },
                ["downloads"] = new JsonArray((string)f["url"]!),
                ["fileSize"] = m.Size,
            });
        }
        var called = mods.GroupBy(m => m.Sha1).ToDictionary(g => g.Key, g => g.First().Name);
        var inside = files.OfType<JsonObject>().Where(f => ((string?)f["path"])?.StartsWith("mods/", StringComparison.Ordinal) == true)
            .Select(f => (called.GetValueOrDefault((string?)f["hashes"]?["sha1"] ?? "") ?? Path.GetFileNameWithoutExtension((string)f["path"]!), false)).ToList();
        var index = new JsonObject
        {
            ["formatVersion"] = 1, ["game"] = "minecraft", ["versionId"] = DateTime.Now.ToString("yyyy.MM.dd-HHmm"), ["name"] = s.Config.Name,
            ["files"] = files,
            ["dependencies"] = new JsonObject { ["minecraft"] = s.Config.McVersion, [LoaderKey(s)] = s.Config.LoaderVersion ?? "*" },
        };
        using var pack = ZipFile.Open(dest, ZipArchiveMode.Create);
        using (var w = new StreamWriter(pack.CreateEntry("modrinth.index.json").Open()))
            w.Write(index.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "modrinth.index.json" };
        foreach (var e in from?.Entries.Where(e => !e.FullName.EndsWith('/') && (e.FullName.StartsWith("overrides/") || e.FullName.StartsWith("client-overrides/"))) ?? [])
        {
            if (e.FullName.StartsWith("overrides/mods/", StringComparison.Ordinal) && e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                using var jar = e.Open();
                var sha = Convert.ToHexString(SHA1.HashData(jar)).ToLowerInvariant();
                if (!here.Contains(sha) || !listed.Add(sha)) continue; // the host took it out, or it's listed already
            }
            if (!names.Add(e.FullName)) continue;
            using var src = e.Open();
            using var dst = pack.CreateEntry(e.FullName).Open();
            src.CopyTo(dst);
        }
        // Mods that aren't on Modrinth travel inside the pack as overrides.
        foreach (var m in client.Where(m => !listed.Contains(m.Sha1)))
        {
            if (names.Add($"overrides/mods/{m.File}")) pack.CreateEntryFromFile(Path.Combine(ModsDir(s), m.File), $"overrides/mods/{m.File}");
            inside.Add((m.Name, true));
        }
        if (server is { } own && names.Add("client-overrides/servers.dat"))
            using (var list = pack.CreateEntry("client-overrides/servers.dat").Open()) list.Write(ServerList(own.name, own.address));
        return inside;

        static string Read(ZipArchiveEntry e)
        {
            using var r = new StreamReader(e.Open());
            return r.ReadToEnd();
        }
    }
}

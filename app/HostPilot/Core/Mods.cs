using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// A server's mods folder: what's installed (read from each jar's fabric.mod.json), what Modrinth knows about
/// each file (by hash), updates, installs with dependencies, and the pack friends need to join.
/// Removed or replaced jars are moved to the server's backup folder, never deleted.
/// </summary>
public static class Mods
{
    const string Api = "https://api.modrinth.com/v2";
    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public sealed record Installed(string File, bool Enabled, string? Id, string Name, string? Version, string Environment,
        long Size, string Sha1);

    static string ModsDir(ServerInstance s) => Path.Combine(s.Dir, "mods");

    public static List<Installed> List(ServerInstance s)
    {
        var dir = ModsDir(s);
        if (!Directory.Exists(dir)) return [];
        var list = new List<Installed>();
        foreach (var f in Directory.GetFiles(dir).Where(f => f.EndsWith(".jar") || f.EndsWith(".jar.disabled")))
        {
            string? id = null, version = null;
            string name = Path.GetFileName(f), env = "*";
            try
            {
                using var zip = ZipFile.OpenRead(f);
                if (zip.GetEntry("fabric.mod.json") is { } e)
                {
                    using var r = new StreamReader(e.Open());
                    var json = JsonNode.Parse(r.ReadToEnd(), documentOptions: Lenient);
                    id = (string?)json?["id"];
                    name = (string?)json?["name"] ?? id ?? name;
                    version = (string?)json?["version"];
                    env = json?["environment"]?.GetValueKind() == JsonValueKind.String ? (string)json["environment"]! : "*";
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or JsonException) { }
            list.Add(new Installed(Path.GetFileName(f), f.EndsWith(".jar"), id, name, version, env, new FileInfo(f).Length, Sha1(f)));
        }
        return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string Sha1(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA1.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>Modrinth facts per installed file: project, whether a newer version exists, which side it runs on.</summary>
    public static async Task<JsonObject> LookupAsync(ServerInstance s, List<Installed> mods, CancellationToken ct = default)
    {
        var result = new JsonObject();
        if (mods.Count == 0) return result;
        var hashes = new JsonArray(mods.Select(m => (JsonNode)m.Sha1).ToArray());
        var current = await PostAsync("/version_files", new JsonObject { ["hashes"] = hashes.DeepClone(), ["algorithm"] = "sha1" }, ct);
        var latest = await PostAsync("/version_files/update", new JsonObject
        {
            ["hashes"] = hashes.DeepClone(), ["algorithm"] = "sha1",
            ["loaders"] = new JsonArray("fabric"), ["game_versions"] = new JsonArray(s.Config.McVersion),
        }, ct);
        var projectIds = current.Select(kv => (string?)kv.Value?["project_id"]).OfType<string>().Distinct().ToList();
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
            var newer = latest[m.Sha1] is JsonObject l && (string?)l["id"] != (string?)v["id"] ? l : null;
            result[m.File] = new JsonObject
            {
                ["projectId"] = pid,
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

    static async Task<JsonObject> PostAsync(string path, JsonObject body, CancellationToken ct)
    {
        using var res = await Http.Client.PostAsync(Api + path,
            new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
        res.EnsureSuccessStatusCode();
        return Json.ParseOrNull(await res.Content.ReadAsStringAsync(ct)) as JsonObject ?? [];
    }

    public static async Task<JsonNode?> SearchAsync(string query, string mc, string type, CancellationToken ct = default)
    {
        var facets = new List<string[]> { new[] { "categories:fabric" }, new[] { $"project_type:{type}" } };
        if (mc.Length > 0) facets.Add([$"versions:{mc}"]);
        if (type == "mod") facets.Add(["server_side:required", "server_side:optional"]);
        var url = $"{Api}/search?limit=30&index=relevance&query={Uri.EscapeDataString(query)}&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}";
        return await Http.GetJsonAsync<JsonNode>(url, ct);
    }

    /// <summary>Installs the newest fitting version of a project and, recursively, its required dependencies.</summary>
    public static async Task InstallAsync(ServerInstance s, string project, IProgress<string> log, CancellationToken ct = default)
    {
        var have = (await LookupAsync(s, List(s), ct)).Select(kv => (string?)kv.Value?["projectId"]).OfType<string>().ToHashSet();
        var queue = new Queue<string>([project]);
        var seen = new HashSet<string>();
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            if (!seen.Add(p)) continue;
            var v = await Modrinth.LatestVersionAsync(p, s.Config.McVersion, "fabric", ct)
                    ?? throw new InvalidOperationException($"{p} has no Fabric {s.Config.McVersion} version on Modrinth.");
            var pid = (string)v["project_id"]!;
            if (have.Contains(pid))
            {
                if (p != project) continue; // dependency already there
                throw new InvalidOperationException("That mod is already installed.");
            }
            var file = await Modrinth.InstallLatestAsync(pid, s.Config.McVersion, "fabric", ModsDir(s), ct);
            have.Add(pid);
            log.Report($"Installed {file}.");
            foreach (var d in v["dependencies"]?.AsArray().OfType<JsonObject>() ?? [])
                if ((string?)d["dependency_type"] == "required" && (string?)d["project_id"] is { } dep)
                    queue.Enqueue(dep);
        }
    }

    public static async Task UpdateAsync(ServerInstance s, string file, CancellationToken ct = default)
    {
        var mod = List(s).FirstOrDefault(m => m.File == file) ?? throw new InvalidOperationException("No such mod.");
        var info = (await LookupAsync(s, [mod], ct))[file] ?? throw new InvalidOperationException("That mod isn't on Modrinth.");
        if ((string?)info["updateId"] == null) throw new InvalidOperationException("It's already the newest version.");
        Retire(s, file);
        await Modrinth.InstallLatestAsync((string)info["projectId"]!, s.Config.McVersion, "fabric", ModsDir(s), ct);
    }

    /// <summary>Moves a jar out of mods/ into the server's backups, so removing is undoable.</summary>
    public static void Retire(ServerInstance s, string file)
    {
        var src = SafeFile(s, file);
        var dest = Path.Combine(Paths.Backups, s.Id, "removed-mods");
        Directory.CreateDirectory(dest);
        File.Move(src, Path.Combine(dest, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Path.GetFileName(src)}"), true);
    }

    public static void SetEnabled(ServerInstance s, string file, bool enabled)
    {
        var src = SafeFile(s, file);
        var dest = enabled ? src.EndsWith(".disabled") ? src[..^".disabled".Length] : src
                           : src.EndsWith(".disabled") ? src : src + ".disabled";
        if (dest != src) File.Move(src, dest);
    }

    static string SafeFile(ServerInstance s, string file)
    {
        if (Path.GetFileName(file) != file) throw new InvalidOperationException("Bad file name.");
        var path = Path.Combine(ModsDir(s), file);
        return File.Exists(path) ? path : throw new InvalidOperationException("No such mod file.");
    }

    // ---------- modpacks ----------

    /// <summary>Makes a new server from a Modrinth .mrpack (Fabric packs): server-side files, then overrides.</summary>
    public static async Task<string> InstallPackAsync(string mrpack, string name, int ramMb, int port, bool cracked, IProgress<string> log, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(mrpack);
        var index = JsonNode.Parse(zip.GetEntry("modrinth.index.json")?.Open() ?? throw new InvalidOperationException("Not a Modrinth pack (no modrinth.index.json)."))!;
        var deps = index["dependencies"]!.AsObject();
        var mc = (string?)deps["minecraft"] ?? throw new InvalidOperationException("The pack doesn't say its Minecraft version.");
        if (deps["fabric-loader"] == null)
            throw new InvalidOperationException("Only Fabric modpacks are supported for now (this one uses " +
                string.Join(", ", deps.Select(d => d.Key).Where(k => k != "minecraft")) + ").");

        var dir = await Creator.CreateFabricAsync(new CreateRequest(name, mc, ramMb, port, cracked, true, Optimize: false), log, ct);
        var files = index["files"]!.AsArray().OfType<JsonObject>()
            .Where(f => (string?)f["env"]?["server"] != "unsupported").ToList();
        var done = 0;
        foreach (var f in files)
        {
            var rel = (string)f["path"]!;
            var dest = Path.GetFullPath(Path.Combine(dir, rel));
            if (!dest.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar)) continue; // path escapes the server folder
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var url = (string)f["downloads"]!.AsArray()[0]!;
            await Http.DownloadAsync(url, dest, (string?)f["hashes"]?["sha1"], null, ct);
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
        File.Copy(mrpack, Path.Combine(dir, "modpack.mrpack"), true); // friends import this same file
        log.Report($"Installed {files.Count} files from the pack.");
        return dir;
    }

    public static async Task<string> DownloadPackAsync(string project, string mc, CancellationToken ct = default)
    {
        var v = await Modrinth.LatestVersionAsync(project, mc, "fabric", ct)
                ?? throw new InvalidOperationException("That modpack has no Fabric version for this Minecraft version.");
        var file = v["files"]!.AsArray().OfType<JsonObject>().First(f => ((string)f["filename"]!).EndsWith(".mrpack"));
        var dest = Path.Combine(Paths.Cache, "packs", (string)file["filename"]!);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        await Http.DownloadAsync((string)file["url"]!, dest, (string?)file["hashes"]?["sha1"], null, ct);
        return dest;
    }

    // ---------- what friends need ----------

    /// <summary>
    /// The files friends need to join: the original .mrpack if the server came from one, otherwise a fresh .mrpack
    /// listing every client-side mod that's on Modrinth, plus a mods.zip with the same jars for launchers like TLauncher.
    /// </summary>
    public static async Task<string> FriendPackAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        var outDir = Path.Combine(Paths.Root, "friend-packs", s.Id);
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        Directory.CreateDirectory(outDir);
        var original = Path.Combine(s.Dir, "modpack.mrpack");
        if (File.Exists(original)) File.Copy(original, Path.Combine(outDir, $"{s.Id}.mrpack"));

        var mods = List(s).Where(m => m.Enabled).ToList();
        var info = await LookupAsync(s, mods, ct);
        var current = await PostAsync("/version_files", new JsonObject
        {
            ["hashes"] = new JsonArray(mods.Select(m => (JsonNode)m.Sha1).ToArray()), ["algorithm"] = "sha1",
        }, ct);
        var client = mods.Where(m =>
                info[m.File] is JsonObject i ? (string?)i["clientSide"] != "unsupported" : m.Environment != "server")
            .Where(m => m.Id != "hostpilot-link") // server-only
            .ToList();
        var files = new JsonArray();
        using (var zip = ZipFile.Open(Path.Combine(outDir, "mods.zip"), ZipArchiveMode.Create))
            foreach (var m in client)
            {
                zip.CreateEntryFromFile(Path.Combine(ModsDir(s), m.File), m.File);
                if (current[m.Sha1] is not JsonObject v) continue;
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
        if (!File.Exists(original))
        {
            var index = new JsonObject
            {
                ["formatVersion"] = 1, ["game"] = "minecraft", ["versionId"] = "1.0.0", ["name"] = s.Config.Name,
                ["files"] = files,
                ["dependencies"] = new JsonObject { ["minecraft"] = s.Config.McVersion, ["fabric-loader"] = s.Config.LoaderVersion ?? "*" },
            };
            using var pack = ZipFile.Open(Path.Combine(outDir, $"{s.Id}.mrpack"), ZipArchiveMode.Create);
            using (var w = new StreamWriter(pack.CreateEntry("modrinth.index.json").Open()))
                w.Write(index.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            // Mods that aren't on Modrinth travel inside the pack as overrides.
            foreach (var m in client.Where(m => current[m.Sha1] is not JsonObject))
                pack.CreateEntryFromFile(Path.Combine(ModsDir(s), m.File), $"overrides/mods/{m.File}");
        }
        log.Report($"{client.Count} client mods packed.");
        return outDir;
    }
}

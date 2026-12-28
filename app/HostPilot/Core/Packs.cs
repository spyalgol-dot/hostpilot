using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Data packs (new worlds, recipes and rules, kept inside the world) and the one resource pack a server can offer
/// everyone who joins. Both work on plain Minecraft and on every server type, with nothing to install for friends.
/// </summary>
public static class Packs
{
    public sealed record Pack(string File, string Name, string? About, bool Enabled, long Size);

    static string On(ServerInstance s) => Path.Combine(s.WorldDir, "datapacks");
    static string Off(ServerInstance s) => Path.Combine(s.WorldDir, "datapacks-off");

    // ---------- data packs ----------

    public static List<Pack> List(ServerInstance s) =>
        Read(On(s), true).Concat(Read(Off(s), false)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

    static IEnumerable<Pack> Read(string dir, bool enabled)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var path in Directory.GetFileSystemEntries(dir))
        {
            var folder = Directory.Exists(path);
            if (!folder && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            string? meta;
            try { meta = folder ? FileText(Path.Combine(path, "pack.mcmeta")) : ZipText(path, "pack.mcmeta"); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { meta = null; }
            if (folder && meta == null) continue; // any other folder isn't a pack
            var file = Path.GetFileName(path);
            yield return new(file, folder ? file : Path.GetFileNameWithoutExtension(file), About(meta), enabled, folder ? 0 : new FileInfo(path).Length);
        }
    }

    static string? FileText(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    static string? ZipText(string zip, string entry)
    {
        using var z = ZipFile.OpenRead(zip);
        if (z.GetEntry(entry) is not { Length: < 1 << 20 } e) return null;
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }

    /// <summary>pack.mcmeta's description: plain text, or Minecraft's list of styled pieces. Colour codes go.</summary>
    internal static string? About(string? meta)
    {
        JsonNode? d;
        try { d = meta == null ? null : JsonNode.Parse(meta, documentOptions: new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?["pack"]?["description"]; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
        var text = System.Text.RegularExpressions.Regex.Replace(Plain(d), "§.", "").Replace('\n', ' ').Trim();
        return text.Length == 0 ? null : text.Length > 200 ? text[..200] + "…" : text;

        static string Plain(JsonNode? n) => n switch
        {
            JsonArray a => string.Concat(a.Select(Plain)),
            JsonObject o => Plain(o["text"] ?? o["fallback"]) + Plain(o["extra"]),
            JsonValue v when v.TryGetValue<string>(out var t) => t,
            _ => "",
        };
    }

    /// <summary>Adds the newest version of a Modrinth data pack that fits this server's Minecraft.</summary>
    public static async Task<string> InstallAsync(ServerInstance s, string project, IProgress<string> log, CancellationToken ct = default)
    {
        var v = await Modrinth.LatestVersionAsync(project, s.Config.McVersion, "datapack", ct)
                ?? throw new InvalidOperationException($"{project} has no data pack for Minecraft {s.Config.McVersion} on Modrinth yet.");
        return await InstallVersionAsync(s, v, log, ct);
    }

    /// <summary>Adds exactly this version of a data pack.</summary>
    internal static async Task<string> InstallVersionAsync(ServerInstance s, JsonObject v, IProgress<string> log, CancellationToken ct = default)
    {
        // Downloaded beside the world first: a world folder never holds half a file.
        var stage = Stage(s);
        try
        {
            var file = await Modrinth.InstallAsync(v, stage, ct);
            return Take(s, Path.Combine(stage, file), log);
        }
        finally { Files.TryDeleteFolder(stage); }
    }

    /// <summary>Adds a data pack from a zip the host picked.</summary>
    public static string Add(ServerInstance s, string zip, IProgress<string> log)
    {
        string? meta;
        try { meta = ZipText(zip, "pack.mcmeta"); }
        catch (InvalidDataException) { throw new InvalidOperationException("That isn't a zip file HostPilot can read."); }
        using (var z = ZipFile.OpenRead(zip))
        {
            var inner = z.Entries.FirstOrDefault(e => e.Name == "pack.mcmeta" && e.FullName != "pack.mcmeta")?.FullName;
            if (meta == null) throw new InvalidOperationException(inner == null ? "That zip isn't a data pack: it has no pack.mcmeta."
                : "The data pack sits in a folder inside that zip. Unpack it, then zip what's in that folder.");
            if (!z.Entries.Any(e => e.FullName.StartsWith("data/", StringComparison.Ordinal)))
                throw new InvalidOperationException("That's a resource pack (looks and sounds), not a data pack. Add it under Resource pack.");
        }
        return Take(s, zip, log);
    }

    static string Stage(ServerInstance s)
    {
        var dir = Path.Combine(s.Dir, ".hostpilot", "pack-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string Take(ServerInstance s, string from, IProgress<string> log)
    {
        var name = Path.GetFileName(from);
        if (File.Exists(Path.Combine(On(s), name)) || File.Exists(Path.Combine(Off(s), name))) throw new InvalidOperationException("That's already there.");
        Directory.CreateDirectory(On(s));
        Files.Move(from, Path.Combine(On(s), name));
        log.Report($"Added the data pack {name}.");
        return name;
    }

    static string Find(ServerInstance s, string file)
    {
        if (Path.GetFileName(file) != file || file is "." or "..") throw new InvalidOperationException("Bad file name.");
        return new[] { Path.Combine(On(s), file), Path.Combine(Off(s), file) }.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p))
               ?? throw new InvalidOperationException("No such data pack.");
    }

    public static void SetEnabled(ServerInstance s, string file, bool on)
    {
        var from = Find(s, file);
        var to = Path.Combine(on ? On(s) : Off(s), file);
        if (from == to) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Files.Move(from, to); // moves a file too
    }

    /// <summary>Takes a data pack out of the world and keeps it with the server's backups.</summary>
    public static void Remove(ServerInstance s, string file)
    {
        var from = Find(s, file);
        var dir = Path.Combine(Paths.Backups, s.Id, "removed-packs");
        Directory.CreateDirectory(dir);
        var to = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{file}");
        if (File.Exists(from)) Files.MoveOver(from, to);
        else
        {
            WorldImport.Copy(from, to); // a folder can't move to another drive
            Directory.Delete(from, true);
        }
    }

    // ---------- the resource pack ----------

    public sealed record Look(string? Url, bool Required, string? Prompt);

    static string PropsFile(ServerInstance s) => Path.Combine(s.Dir, "server.properties");

    public static Look Resource(ServerInstance s)
    {
        var p = PropertiesFile.Load(PropsFile(s));
        string? prompt = null;
        try { prompt = p.Get("resource-pack-prompt") is { Length: > 0 } t ? About(new JsonObject { ["pack"] = new JsonObject { ["description"] = JsonNode.Parse(t) } }.ToJsonString()) : null; }
        catch (JsonException) { /* written by hand: leave it out */ }
        return new(p.Get("resource-pack") is { Length: > 0 } url ? url : null, p.Get("require-resource-pack") == "true", prompt);
    }

    /// <summary>
    /// Offers a resource pack to everyone who joins: a Modrinth project, or an address the host pasted. Minecraft wants the
    /// file's fingerprint too, so a pasted one is downloaded once to work it out.
    /// </summary>
    public static async Task<string> SetResourceAsync(ServerInstance s, string? project, string? url, bool required, string? prompt, IProgress<string> log, CancellationToken ct = default)
    {
        string sha1;
        if (!string.IsNullOrWhiteSpace(project))
        {
            var v = await Modrinth.LatestVersionAsync(project, s.Config.McVersion, "minecraft", ct)
                    ?? throw new InvalidOperationException($"{project} has no version for Minecraft {s.Config.McVersion} on Modrinth yet.");
            var files = v["files"]!.AsArray().OfType<JsonObject>().ToList();
            var file = files.FirstOrDefault(f => (bool?)f["primary"] == true) ?? files.First();
            url = (string)file["url"]!;
            sha1 = (string)file["hashes"]!["sha1"]!;
        }
        else
        {
            url = (url ?? "").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
                throw new InvalidOperationException("Paste the pack's download address. It starts with https://");
            log.Report("Downloading the pack once to work out its fingerprint…");
            var stage = Stage(s);
            try
            {
                var zip = Path.Combine(stage, "pack.zip");
                await Http.DownloadAsync(url, zip, null, log, ct);
                try
                {
                    if (ZipText(zip, "pack.mcmeta") == null) throw new InvalidDataException();
                }
                catch (InvalidDataException) { throw new InvalidOperationException("That address doesn't give a resource pack. It has to be the direct download of the .zip, not a page about it."); }
                await using var f = File.OpenRead(zip);
                sha1 = Convert.ToHexString(await SHA1.HashDataAsync(f, ct)).ToLowerInvariant();
            }
            finally { Files.TryDeleteFolder(stage); }
        }
        Write(s, url, sha1, required, prompt);
        return "Everyone who joins is offered the resource pack from the next start.";
    }

    public static void ClearResource(ServerInstance s) => Write(s, "", "", false, null);

    static void Write(ServerInstance s, string url, string sha1, bool required, string? prompt)
    {
        var p = PropertiesFile.Load(PropsFile(s));
        p.Set("resource-pack", url);
        p.Set("resource-pack-sha1", sha1);
        p.Set("require-resource-pack", required ? "true" : "false");
        p.Set("resource-pack-prompt", string.IsNullOrWhiteSpace(prompt) ? "" : JsonSerializer.Serialize(new { text = prompt.Trim() }));
        p.Save(PropsFile(s));
    }
}

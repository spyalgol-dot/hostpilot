using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Takes what item pictures need (models, textures, names) out of the game, a mod or a resource pack, once per file, and
/// keeps it as one small zip in the cache, named after the file's fingerprint.
/// Jars and packs are other people's files: nothing in them is run or unpacked to a folder, only names that fit are read,
/// and how much of each is read has a limit that doesn't trust what the file says about itself.
/// </summary>
public static partial class ItemPacks
{
    /// <summary>Goes up when what's kept changes, so older ones are made again.</summary>
    const string Edition = "2";
    internal const string AboutFile = "about.json";
    const int MaxFiles = 80_000, MaxEntries = 400_000, MaxNested = 400, MaxDepth = 3;
    const long MaxOne = 4 << 20, MaxLang = 8 << 20, MaxAll = 400L << 20, MaxJar = 256L << 20, MaxOuter = 1L << 30;

    static string Folder => Directory.CreateDirectory(Path.Combine(Paths.Cache, "art")).FullName;

    [GeneratedRegex(@"\Aassets/[a-z0-9_.-]+/(?:(?:items|models)/[a-z0-9_./-]+\.json|models/[a-z0-9_./-]+\.(?:obj|mtl)|textures/[a-z0-9_./-]+\.png(?:\.mcmeta)?|lang/(?:en_us|de_de|es_es|fr_fr|pt_br)\.json)\z")]
    private static partial Regex Wanted();
    /// <summary>Folders of textures no item is drawn with.</summary>
    [GeneratedRegex(@"\Aassets/[^/]+/textures/(?:gui|font|environment|map|misc|painting|particle|particles|colormap|mob_effect|effect|trims|skybox|sky)/")]
    private static partial Regex Useless();
    [GeneratedRegex(@"\A[a-z0-9_][a-z0-9_.-]*\z")] private static partial Regex Folder_();

    internal static bool Keep(string name) => Wanted().IsMatch(name) && !name.Contains("..") && !name.Contains("//") && !Useless().IsMatch(name);

    // ---------- fingerprints ----------

    static readonly Dictionary<string, string> Known = [];

    /// <summary>The file's SHA-1. Worked out once per path, size and time, because a big modpack is hundreds of megabytes.</summary>
    internal static string Sha1(string file)
    {
        var info = new FileInfo(file);
        var key = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        lock (Known) if (Known.TryGetValue(key, out var known)) return known;
        using var f = File.OpenRead(file);
        var sha1 = Convert.ToHexString(SHA1.HashData(f)).ToLowerInvariant();
        lock (Known) Known[key] = sha1;
        return sha1;
    }

    // ---------- one file ----------

    /// <summary>The kept part of a jar or pack, made now if it wasn't yet. Its path in the cache.</summary>
    public static string Of(string file, string? sha1 = null, bool pack = false)
    {
        var kept = Path.Combine(Folder, $"{sha1 ?? Sha1(file)}-{(pack ? "p" : "m")}{Edition}.zip");
        if (File.Exists(kept))
        {
            // Marks it as still in use (Tidy).
            try { File.SetLastWriteTimeUtc(kept, DateTime.UtcNow); } catch (IOException) { }
            return kept;
        }
        var part = $"{kept}.{Guid.NewGuid():N}.part";
        try
        {
            using (var to = ZipFile.Open(part, ZipArchiveMode.Create)) new Job(to, pack).Run(file);
            Files.MoveOver(part, kept);
        }
        finally { if (File.Exists(part)) File.Delete(part); }
        return kept;
    }

    /// <summary>Drops what no server has used for a month and a half.</summary>
    public static void Tidy()
    {
        foreach (var f in Directory.GetFiles(Folder))
            try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-45)) File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Whether a kept file is there already, so a slow first look can say so.</summary>
    public static bool Has(string sha1, bool pack = false) => File.Exists(Path.Combine(Folder, $"{sha1}-{(pack ? "p" : "m")}{Edition}.zip"));

    /// <summary>At most <paramref name="max"/> bytes of an entry, or null when it holds more, whatever size it claims.</summary>
    internal static byte[]? Bytes(ZipArchiveEntry e, long max)
    {
        if (e.Length > max) return null;
        using var from = e.Open();
        using var to = new MemoryStream((int)Math.Min(e.Length, 1 << 20));
        var buf = new byte[16384];
        for (int n; (n = from.Read(buf)) > 0;)
        {
            if (to.Length + n > max) return null;
            to.Write(buf, 0, n);
        }
        return to.ToArray();
    }

    sealed class Job(ZipArchive to, bool pack)
    {
        readonly HashSet<string> _have = [];
        readonly JsonArray _mods = [];
        long _bytes;
        int _nested;

        public void Run(string file)
        {
            if (new FileInfo(file).Length <= MaxOuter)
                try
                {
                    using var zip = ZipFile.OpenRead(file);
                    Read(zip, 0);
                }
                catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException) { /* damaged: what was read counts */ }
            Put(AboutFile, JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["mods"] = _mods }));
        }

        void Read(ZipArchive zip, int depth)
        {
            if (zip.Entries.Count > MaxEntries) return;
            var spaces = new SortedSet<string>(StringComparer.Ordinal);
            var inside = new List<ZipArchiveEntry>();
            foreach (var e in zip.Entries)
            {
                var name = e.FullName;
                if (!pack && name.EndsWith(".jar", StringComparison.Ordinal) && (name.StartsWith("META-INF/jars/") || name.StartsWith("META-INF/jarjar/"))) { inside.Add(e); continue; }
                // A resource pack can keep versions for other Minecraft releases in folders of their own (overlays).
                var plain = pack && !name.StartsWith("assets/") && name.IndexOf('/') is > 0 and var cut && Folder_().IsMatch(name[..cut]) ? name[(cut + 1)..] : name;
                if (!Keep(plain)) continue;
                spaces.Add(plain.Split('/')[1]);
                if (_have.Contains(name)) continue;
                if (Take(e, name.EndsWith(".json") && plain.Contains("/lang/") ? MaxLang : MaxOne) is { } data) Put(name, data);
            }
            if (pack)
            {
                if (zip.GetEntry("pack.mcmeta") is { } meta && Take(meta, MaxOne) is { } text) Put("pack.mcmeta", text);
                return;
            }
            if (zip.GetEntry("version.json") is { } version && depth == 0 && Take(version, MaxOne) is { } v) Put("version.json", v);
            if (spaces.Count > 0) About(zip, spaces);
            if (depth >= MaxDepth) return;
            foreach (var e in inside)
            {
                if (++_nested > MaxNested) return;
                // Into a file of its own first: a zip can only be read when it can be jumped around in.
                var temp = Path.Combine(Path.GetTempPath(), $"hp-{Guid.NewGuid():N}.tmp");
                using var f = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
                try
                {
                    if (!Copy(e, f)) continue;
                    f.Position = 0;
                    using var jar = new ZipArchive(f, ZipArchiveMode.Read, true);
                    Read(jar, depth + 1);
                }
                catch (InvalidDataException) { /* one damaged jar inside doesn't lose the rest */ }
            }
        }

        /// <summary>The mod's own name and picture, for the filter and for items that can't be drawn.</summary>
        void About(ZipArchive zip, SortedSet<string> spaces)
        {
            var (id, name, icon) = Mods.Describe(zip);
            string? file = null;
            if (icon?.TrimStart('/', '.') is { Length: > 0 } path && zip.GetEntry(path) is { } e && Take(e, 1 << 20) is { } png && Png.Is(png))
                Put(file = $"icon/{_mods.Count}.png", png);
            _mods.Add(new JsonObject
            {
                ["id"] = id, ["name"] = name, ["icon"] = file,
                ["spaces"] = new JsonArray(spaces.Select(s => (JsonNode)s).ToArray()),
            });
        }

        byte[]? Take(ZipArchiveEntry e, long max)
        {
            if (_have.Count >= MaxFiles || _bytes > MaxAll) return null;
            try { return Bytes(e, max); }
            catch (InvalidDataException) { return null; }
        }

        bool Copy(ZipArchiveEntry e, Stream f)
        {
            if (e.Length > MaxJar || _bytes > MaxAll) return false;
            using var from = e.Open();
            var buf = new byte[65536];
            long all = 0;
            for (int n; (n = from.Read(buf)) > 0;)
            {
                if ((all += n) > MaxJar) return false;
                f.Write(buf, 0, n);
            }
            return true;
        }

        void Put(string name, byte[] data)
        {
            if (!_have.Add(name)) return;
            _bytes += data.Length;
            using var s = to.CreateEntry(name, name.EndsWith(".png") ? CompressionLevel.NoCompression : CompressionLevel.Fastest).Open();
            s.Write(data);
        }
    }

    // ---------- the game itself ----------

    static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>The game's own models, textures and names, from the client jar Mojang gives every launcher (downloaded once per version).</summary>
    public static async Task<string> GameAsync(string mc, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var client = (await Versions.VersionJsonAsync(mc, ct))["downloads"]?["client"] ?? throw new InvalidOperationException($"No client download for {mc}.");
            var sha1 = (string?)client["sha1"] ?? throw new InvalidOperationException($"No client download for {mc}.");
            if (Has(sha1)) return Of("", sha1);
            var jar = Path.Combine(Paths.Cache, $"client-{ServerTypes.Exact(mc)}.jar");
            await Http.DownloadAsync((string)client["url"]!, jar, sha1, null, ct);
            var kept = await Task.Run(() => Of(jar, sha1), ct);
            File.Delete(jar);
            // Before 0.13 the pictures were unpacked to a folder instead.
            Files.TryDeleteFolder(Path.Combine(Paths.Cache, "assets", ServerTypes.Exact(mc)));
            return kept;
        }
        finally { Gate.Release(); }
    }

    /// <summary>The game's names in another language: they aren't in the jar, but beside it. Null when they can't be had.</summary>
    public static async Task<string?> GameNamesAsync(string mc, string lang, CancellationToken ct = default)
    {
        if ((await Versions.VersionJsonAsync(mc, ct))["assetIndex"] is not { } index) return null;
        var file = Path.Combine(Folder, $"index-{ServerTypes.Exact((string)index["id"]!)}-{(string)index["sha1"]!}.json");
        if (!File.Exists(file)) await Http.DownloadAsync((string)index["url"]!, file, (string)index["sha1"]!, null, ct);
        var hash = (string?)Json.ReadNode(file)?["objects"]?[$"minecraft/lang/{lang}.json"]?["hash"];
        if (hash == null || !Regex.IsMatch(hash, @"\A[0-9a-f]{40}\z")) return null;
        var names = Path.Combine(Folder, $"lang-{hash}.json");
        if (!File.Exists(names)) await Http.DownloadAsync($"https://resources.download.minecraft.net/{hash[..2]}/{hash}", names, hash, null, ct);
        return names;
    }

    // ---------- a server's files ----------

    /// <summary>Where plugins that add their own items leave the resource pack they send to players.</summary>
    static readonly string[] PluginPacks =
    [
        "plugins/ItemsAdder/output/generated.zip", "plugins/Oraxen/pack/pack.zip", "plugins/Nexo/pack/pack.zip",
        "plugins/CraftEngine/generated/resource_pack.zip",
    ];

    /// <summary>The server's switched-on mods, then the resource packs its players see, the topmost last.</summary>
    internal static (List<string> mods, List<string> packs) FilesOf(ServerInstance s)
    {
        var mods = ServerTypes.AddonDir(s.Config) == "mods" && Path.Combine(s.Dir, "mods") is var dir && Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*.jar").Order(StringComparer.Ordinal).ToList() : [];
        return (mods, PluginPacks.Select(p => Path.Combine(s.Dir, p.Replace('/', Path.DirectorySeparatorChar))).Where(File.Exists).ToList());
    }

    const long MaxPack = 512L << 20;

    /// <summary>The kept part of the resource pack the server offers (Packs.Resource). It's fetched the way each player's game fetches it.</summary>
    internal static async Task<string?> OfferedAsync(string url, string? sha1, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        if (sha1 is not { Length: 40 } || !Regex.IsMatch(sha1, @"\A[0-9a-f]{40}\z")) sha1 = null;
        if (sha1 != null && Has(sha1, true)) return Of("", sha1, true);
        var file = Path.Combine(Folder, $"offered-{Guid.NewGuid():N}.zip");
        try
        {
            await Http.DownloadAsync(url, file, sha1, null, ct, max: MaxPack);
            return await Task.Run(() => Of(file, sha1, true), ct);
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".part");
        }
    }
}

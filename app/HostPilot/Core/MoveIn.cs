using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Moving a Minecraft server here from Aternos or any other host: from the world or backup the host lets people
/// download, or a folder with the server's files. <see cref="LookAsync"/> unpacks it and works out what it was, the host
/// checks that in the panel, and <see cref="CreateAsync"/> makes a server of it.
///
/// The files can come from anywhere, so nothing in them runs by itself: programs and scripts stay behind, and a mod or
/// plugin that Modrinth doesn't know arrives switched off unless the host says to turn it on.
/// </summary>
public static partial class MoveIn
{
    public sealed record World(string Folder, string Name, string? McVersion, bool Snapshot);
    public sealed record Addon(string File, bool Known);
    /// <summary>What the panel shows. Type is a server type HostPilot can make; Was is what it ran on, in the host's words.</summary>
    public sealed record Found(string Id, string Name, List<World> Worlds, string Type, string Was, string? Build, string? AddonDir, List<Addon> Addons,
        bool? Cracked, bool KnowsNames, int Players, List<string> Ops, int Whitelisted, int Banned, List<string> Left, long Bytes);
    public sealed record Request(string Id, string Name, string World, string Loader, string McVersion, int RamMb, int Port, bool AllowCracked, bool AcceptEula,
        bool TurnOnUnknown, bool KeepOps);

    /// <summary>One waiting move: the unpacked files, and where in them the server and its worlds are.</summary>
    sealed class Waiting
    {
        public required Found Found;
        public required string Dir, Server;
        public bool Busy;
    }

    static readonly Dictionary<string, Waiting> Moves = [];
    static string Root => Path.Combine(Paths.Cache, "move-in");
    public const long MaxUpload = 60L << 30;

    // ---------- reading what they have ----------

    /// <summary>A place for an upload. Moves that were left lying around (the app closed halfway) are cleared first.</summary>
    public static string NewUpload()
    {
        Directory.CreateDirectory(Root);
        foreach (var old in Directory.GetFileSystemEntries(Root))
        {
            lock (Moves) if (Moves.ContainsKey(Path.GetFileName(old))) continue;
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(old) < TimeSpan.FromHours(3)) continue; // may still be arriving
            try { if (Directory.Exists(old)) Directory.Delete(old, true); else File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return Path.Combine(Root, $"{Guid.NewGuid():n}.upload");
    }

    /// <summary>A folder on this PC: a launcher's singleplayer world, or a server copied over with FTP. It is only read.</summary>
    public static string CheckFolder(string? folder)
    {
        var from = (folder ?? "").Trim().Trim('"');
        if (from.Length == 0 || !Path.IsPathFullyQualified(from) || !Directory.Exists(from)) throw new InvalidOperationException("That folder doesn't exist. Paste the full path of the folder with the server or world in it.");
        from = Path.GetFullPath(from);
        if (string.Equals(from.TrimEnd('\\', '/'), Path.GetPathRoot(from)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Pick the server's own folder, not a whole drive.");
        if ((from + Path.DirectorySeparatorChar).StartsWith(Path.GetFullPath(Paths.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That folder is already part of HostPilot.");
        return from;
    }

    /// <summary>Unpacks a download (or copies a folder) and says what's in it.</summary>
    public static async Task<Found> LookAsync(string from, CancellationToken ct = default)
    {
        var id = Guid.NewGuid().ToString("n");
        var dir = Path.Combine(Root, id);
        Directory.CreateDirectory(dir);
        try
        {
            var names = await Task.Run(() => Unpack(from, dir, ct), ct);
            var move = await UnderstandAsync(id, dir, names, ct);
            lock (Moves) Moves[id] = move;
            return move.Found;
        }
        catch
        {
            Delete(dir);
            throw;
        }
    }

    public static void Forget(string id)
    {
        Waiting? move;
        lock (Moves) if (!Moves.TryGetValue(id, out move) || move.Busy) return; else Moves.Remove(id);
        Delete(move.Dir);
    }

    static void Delete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // cleared at a later move
    }

    // Folders HostPilot makes again itself, or that only take room.
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "logs", "crash-reports", "debug", "libraries", "versions", "cache", "bundler", ".cache", ".fabric", ".mixin.out", ".git", "backups", "simplebackups", "__MACOSX", "jre", "jdk", "java", "runtime",
    };

    /// <summary>Which files are worth unpacking. Jars only as mods and plugins; never a program or script.</summary>
    internal static bool Keep(string path)
    {
        var parts = path.Split('/');
        if (parts.Take(Math.Min(2, parts.Length - 1)).Any(Skip.Contains)) return false;
        var jar = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
        if (!jar) return WorldFiles.Safe("world/" + path);
        return parts.Length is 2 or 3 or 4 && parts[^2] is "mods" or "plugins" && WorldFiles.Safe("world/" + path + ".x");
    }

    /// <summary>Unpacks what's worth keeping and returns every file name it saw, because the ones left out (libraries) tell what the server was.</summary>
    static List<string> Unpack(string from, string dir, CancellationToken ct)
    {
        var names = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // World/a and world/a are one file on Windows
        var free = new DriveInfo(Path.GetFullPath(dir)).AvailableFreeSpace - (1L << 30);
        var buffer = new byte[1 << 17];

        void Take(string path, Func<Stream?> open, bool close = true)
        {
            ct.ThrowIfCancellationRequested();
            path = path.Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
            if (names.Count >= WorldFiles.MaxFiles) throw new InvalidOperationException($"There are more than {WorldFiles.MaxFiles:N0} files in there. Leave out what the server doesn't need, like its old backups.");
            names.Add(path);
            if (!Keep(path) || !taken.Add(path)) return;
            var to = Path.Combine(dir, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            var src = open();
            using var closing = close ? src : null; // the tar reader still needs its own
            using var dst = new FileStream(to, FileMode.CreateNew);
            // Counted while writing, not by the size the archive claims.
            for (int n; src != null && (n = src.Read(buffer)) > 0;)
            {
                if ((free -= n) < 0) throw new InvalidOperationException("There isn't enough room on this PC's drive to unpack that. Free some space and try again.");
                dst.Write(buffer, 0, n);
            }
        }

        try
        {
            if (Directory.Exists(from))
            {
                var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                // ReadWrite share: the world may be open in the game right now.
                foreach (var f in Directory.EnumerateFiles(from, "*", all))
                    Take(Path.GetRelativePath(from, f), () => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return names;
            }
            using var file = File.OpenRead(from);
            var head = new byte[512];
            var got = file.ReadAtLeast(head, head.Length, false);
            file.Position = 0;
            if (got > 1 && head[0] == 'P' && head[1] == 'K')
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\'))) Take(e.FullName, e.Open);
            }
            else if (got > 1 && head[0] == 0x1f && head[1] == 0x8b)
            {
                using var gz = new GZipStream(file, CompressionMode.Decompress);
                Tar(gz);
            }
            else if (got > 262 && head.AsSpan(257, 5).SequenceEqual("ustar"u8)) Tar(file);
            else throw new InvalidOperationException("HostPilot reads .zip and .tar.gz downloads. Unpack this one yourself, then paste the folder's path instead.");
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or FormatException or NotSupportedException)
        {
            throw new InvalidOperationException("HostPilot can't read that file. It may not have finished downloading: download it again and try once more.");
        }
        return names;

        void Tar(Stream s)
        {
            using var tar = new TarReader(s);
            while (tar.GetNextEntry() is { } e)
            {
                if (e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile) // no links: they could point anywhere
                    Take(e.Name, () => e.DataStream, close: false);
                // Read files that stay behind too: .NET 8 loses its place in a .tar.gz when one is skipped.
                while (e.DataStream?.Read(buffer) > 0) { }
            }
        }
    }

    // ---------- what it was ----------

    static async Task<Waiting> UnderstandAsync(string id, string dir, List<string> names, CancellationToken ct)
    {
        static string Up(string p) => p.LastIndexOf('/') is >= 0 and var at ? p[..at] : "";
        static int Depth(string p) => p.Length == 0 ? 0 : p.Count(c => c == '/') + 1;

        // Worlds are wherever a level.dat is. Paper keeps one in its Nether and End folders too; those belong to their world.
        var all = names.Where(n => (n == "level.dat" || n.EndsWith("/level.dat", StringComparison.Ordinal)) && Keep(n)).Select(Up).ToHashSet();
        var worlds = all.Where(w => !Dimensions.Any(d => w.EndsWith(d.Suffix, StringComparison.Ordinal) && all.Contains(w[..^d.Suffix.Length])))
            .Where(w => !w.Split('/').Contains("plugins")).OrderBy(Depth).ThenBy(w => w.Length).ThenBy(w => w, StringComparer.Ordinal).ToList();
        if (worlds.Count == 0) throw new InvalidOperationException("There's no Minecraft world in there (no level.dat). Check that you picked the world or server backup.");

        var props = names.Where(n => n == "server.properties" || n.EndsWith("/server.properties", StringComparison.Ordinal)).Select(Up).OrderBy(Depth).FirstOrDefault();
        var server = props ?? Up(worlds[0]);
        worlds = worlds.Where(w => w.Length > 0 && Up(w) == server || w == worlds[0]).ToList(); // the ones this server had, not a copy deep in some folder
        var settings = PropertiesFile.Load(At(dir, server, "server.properties"));
        if (settings.Get("level-name") is { } main && worlds.Find(w => w.Length > 0 && w[(w.LastIndexOf('/') + 1)..] == main) is { } first)
        {
            worlds.Remove(first);
            worlds.Insert(0, first);
        }

        var levels = worlds.ToDictionary(w => w, w => LevelDat.Read(At(dir, w)));
        var level = levels[worlds[0]];
        if (level.Bedrock) throw new InvalidOperationException("That's a Bedrock world (phones, consoles and the Windows app). HostPilot runs Java Edition servers, which can't open it.");

        var inServer = names.Where(n => server.Length == 0 || n.StartsWith(server + "/", StringComparison.Ordinal)).Select(n => server.Length == 0 ? n : n[(server.Length + 1)..]).ToHashSet();
        var (type, was, build) = props != null || inServer.Any(n => n.StartsWith("mods/") || n.StartsWith("plugins/"))
            ? Kind(inServer, Path.Combine(At(dir, server), "mods"), level.Brands) : KindFromWorld(level.Brands);
        var addonDir = ServerTypes.Find(type)?.AddonDir;
        var addons = new List<Addon>();
        if (addonDir != null && Directory.Exists(At(dir, server, addonDir)))
        {
            var jars = Directory.GetFiles(At(dir, server, addonDir)).Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)).ToList();
            var hashes = jars.ToDictionary(f => f, Sha512);
            var known = await KnownFiles(hashes.Values.Distinct().ToList(), ct);
            addons = jars.Select(f => new Addon(Path.GetFileName(f), known.Contains(hashes[f]))).OrderBy(a => a.File, StringComparer.OrdinalIgnoreCase).ToList();
        }

        var players = PlayerIds(At(dir, worlds[0]));
        // Mojang's IDs are random (version 4); an offline server makes them from the name (version 3).
        bool? cracked = settings.Get("online-mode") is { } mode ? ServerInstance.Unchecked(mode.Trim())
            : players.Count == 0 ? null : players.Count(p => p[14] == '3') > players.Count(p => p[14] == '4');
        var brought = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mods", "plugins", "config", "defaultconfigs" };
        var left = props == null ? [] : inServer.Where(n => n.Contains('/')).Select(n => n[..n.IndexOf('/')]).Distinct()
            .Where(t => !Skip.Contains(t) && !brought.Contains(t) && !worlds.Any(w => Path.GetFileName(w) == t || Dimensions.Any(d => Path.GetFileName(w) + d.Suffix == t)))
            .Order(StringComparer.OrdinalIgnoreCase).Take(20).ToList();

        var name = Clean(settings.Get("motd")) ?? Clean(level.Name) ?? "Moved server";
        return new Waiting
        {
            Dir = dir, Server = server,
            Found = new Found(id, name, worlds.Select(w => new World(w, Clean(levels[w].Name) ?? Path.GetFileName(w), Version(levels[w].McVersion), levels[w].Snapshot || Version(levels[w].McVersion) == null && levels[w].McVersion != null)).ToList(),
                type, was, build, addonDir, addons, cracked, List(At(dir, server, "usercache.json")).Count > 0, players.Count,
                List(At(dir, server, "ops.json")).Select(o => Clean((string?)o["name"]) ?? "?").ToList(), List(At(dir, server, "whitelist.json")).Count, List(At(dir, server, "banned-players.json")).Count,
                left, Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)),
        };
    }

    static readonly (string Suffix, string Inside)[] Dimensions = [("_nether", "DIM-1"), ("_the_end", "DIM1")];

    static string At(string dir, params string[] path) => path.Aggregate(dir, (a, b) => b.Length == 0 ? a : Path.Combine(a, b.Replace('/', Path.DirectorySeparatorChar)));

    [GeneratedRegex(@"^(1\.\d{1,2}(\.\d{1,2})?|[2-9]\d\.\d{1,2}(\.\d{1,2})?)$")]
    private static partial Regex Release();

    static string? Version(string? v) => v != null && Release().IsMatch(v) ? v : null;

    /// <summary>A name fit to show and to call a server: no colour codes, one line, not too long.</summary>
    static string? Clean(string? text)
    {
        if (text == null) return null;
        var t = Regex.Replace(Regex.Replace(text, "§.", ""), @"[\s\p{C}]+", " ").Trim();
        if (t.Length > 40) t = t[..40].Trim();
        return t.Length == 0 || t == "A Minecraft Server" || t.StartsWith('{') ? null : t;
    }

    static List<JsonObject> List(string file)
    {
        try { return File.Exists(file) && new FileInfo(file).Length < 32 << 20 && Json.ParseOrNull(File.ReadAllText(file)) is JsonArray a ? a.OfType<JsonObject>().ToList() : []; }
        catch (IOException) { return []; }
    }

    static List<string> PlayerIds(string world) => new[] { Path.Combine(world, "playerdata"), Path.Combine(world, "players", "data") }.Where(Directory.Exists)
        .SelectMany(d => Directory.GetFiles(d, "*.dat")).Select(f => Path.GetFileNameWithoutExtension(f)!).Where(n => Guid.TryParseExact(n, "D", out _)).Distinct().ToList();

    [GeneratedRegex(@"^libraries/net/(?:neoforged/neoforge|minecraftforge/forge)/([^/]+)/")]
    private static partial Regex ModBuild();

    /// <summary>The server's own files say best what it was; then its mods; then what the world remembers.</summary>
    internal static (string type, string was, string? build) Kind(IReadOnlySet<string> files, string modsDir, string[] brands)
    {
        string? Build(string of) => files.Where(f => f.StartsWith($"libraries/net/{of}/", StringComparison.Ordinal)).Select(f => ModBuild().Match(f)).Where(m => m.Success)
            .Select(m => m.Groups[1].Value).Select(v => v.LastIndexOf('-') is > 0 and var at && of.StartsWith("mine", StringComparison.Ordinal) ? v[(at + 1)..] : v) // 1.20.1-47.2.0
            .Where(v => Regex.IsMatch(v, @"^\d+(\.\d+){1,3}(-beta)?$")).OrderByDescending(v => v, Comparer<string>.Create(ServerTypes.Compare)).FirstOrDefault();

        if (files.Contains("purpur.yml")) return ("purpur", "Purpur", null);
        if (files.Contains("config/paper-global.yml") || files.Contains("paper.yml") || files.Contains("paper-global.yml")) return ("paper", "Paper", null);
        if (files.Contains("spigot.yml") || files.Contains("bukkit.yml")) return ("paper", "Spigot", null);
        if (files.Any(f => f.StartsWith("libraries/net/neoforged/neoforge/", StringComparison.Ordinal))) return ("neoforge", "NeoForge", Build("neoforged/neoforge"));
        if (files.Any(f => f.StartsWith("libraries/net/minecraftforge/forge/", StringComparison.Ordinal))) return ("forge", "Forge", Build("minecraftforge/forge"));
        if (files.Any(f => f.Contains("quilt-loader", StringComparison.Ordinal) || f.StartsWith("quilt-server", StringComparison.Ordinal))) return ("fabric", "Quilt", null);
        if (files.Any(f => f.StartsWith(".fabric/", StringComparison.Ordinal) || f.StartsWith("fabric-server", StringComparison.Ordinal))) return ("fabric", "Fabric", null);

        if (Directory.Exists(modsDir))
        {
            var kinds = Directory.GetFiles(modsDir, "*.jar").Take(200).Select(ModKind).OfType<string>().GroupBy(k => k).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            if (kinds != null) return (kinds, ServerTypes.Get(kinds).Name, null);
        }
        if (files.Any(f => f.StartsWith("plugins/", StringComparison.Ordinal))) return ("paper", "Paper or Spigot", null);
        return KindFromWorld(brands);
    }

    /// <summary>A world remembers every kind of server it was saved on. Nothing there, or plain Minecraft: Fabric, which friends join with plain Minecraft too.</summary>
    static (string type, string was, string? build) KindFromWorld(string[] brands)
    {
        foreach (var b in brands.Reverse())
            switch (b.ToLowerInvariant())
            {
                case "purpur": return ("purpur", "Purpur", null);
                case "paper" or "pufferfish" or "folia" or "leaf": return ("paper", "Paper", null);
                case "spigot" or "craftbukkit" or "bukkit": return ("paper", "Spigot", null);
                case "neoforge": return ("neoforge", "NeoForge", null);
                case "forge": return ("forge", "Forge", null);
                case "fabric": return ("fabric", "Fabric", null);
                case "quilt": return ("fabric", "Quilt", null);
            }
        return ("fabric", "plain Minecraft", null);
    }

    static string? ModKind(string jar)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jar);
            return zip.GetEntry("META-INF/neoforge.mods.toml") != null ? "neoforge" : zip.GetEntry("fabric.mod.json") != null ? "fabric" : zip.GetEntry("META-INF/mods.toml") != null || zip.GetEntry("mcmod.info") != null ? "forge" : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
    }

    static string Sha512(string file)
    {
        using var f = File.OpenRead(file);
        return Convert.ToHexString(SHA512.HashData(f)).ToLowerInvariant();
    }

    /// <summary>Which of these files are published on Modrinth. Without internet: none, so they all count as unknown. Swappable for tests.</summary>
    internal static Func<List<string>, CancellationToken, Task<HashSet<string>>> KnownFiles = async (sha512, ct) =>
    {
        if (sha512.Count == 0) return [];
        try { return await Mods.PublishedAsync(sha512, ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return []; }
    };

    // ---------- making the server ----------

    /// <summary>How the server is made; swappable so tests don't download Minecraft.</summary>
    internal static Func<CreateRequest, IProgress<string>, Task<string>> Create = (r, log) => Creator.CreateMinecraftAsync(r, log);

    /// <summary>Checks before the job starts, so the host sees a mistake in the dialog.</summary>
    public static void Check(Request r)
    {
        Waiting? move;
        lock (Moves) Moves.TryGetValue(r.Id ?? "", out move);
        if (move == null) throw new InvalidOperationException("HostPilot no longer has those files. Pick the download again.");
        if (move.Busy) throw new InvalidOperationException("That server is already being made.");
        if (!r.AcceptEula) throw new InvalidOperationException("Accept the Minecraft EULA first.");
        if (string.IsNullOrWhiteSpace(r.Name)) throw new InvalidOperationException("Give the server a name.");
        ServerTypes.Get(r.Loader);
        var world = move.Found.Worlds.Find(w => w.Folder == r.World) ?? throw new InvalidOperationException("Pick the world to bring.");
        // Minecraft upgrades a world when a newer version opens it, but an older one damages it.
        if (Version(r.McVersion) == null) throw new InvalidOperationException("Pick a Minecraft version.");
        if (world.McVersion != null && ServerTypes.Compare(r.McVersion, world.McVersion) < 0)
            throw new InvalidOperationException($"This world was last played on Minecraft {world.McVersion}. An older version would damage it, so pick {world.McVersion} or newer.");
    }

    public static async Task<string> CreateAsync(ServerManager mgr, Request r, IProgress<string> log)
    {
        Check(r);
        Waiting move;
        lock (Moves)
        {
            move = Moves[r.Id];
            if (move.Busy) throw new InvalidOperationException("That server is already being made.");
            move.Busy = true;
        }
        var done = false;
        string? dir = null;
        try
        {
            var found = move.Found;
            var same = Family(r.Loader) == Family(found.Type);
            var build = r.Loader == found.Type && r.McVersion == found.Worlds.Find(w => w.Folder == r.World)!.McVersion ? found.Build : null;
            dir = await Create(new CreateRequest(r.Name.Trim(), r.McVersion, r.RamMb, r.Port, r.AllowCracked, true, Optimize: !same || found.Addons.Count == 0, r.Loader, build), log);
            log.Report("Putting everything in place…");
            var notes = await Task.Run(() => Place(move, r, dir, same));
            var s = mgr.Add(dir);
            done = true;
            if (found.Cracked is { } was && was != r.AllowCracked && found.KnowsNames)
            {
                log.Report("Matching everyone's items to their new player IDs…");
                // The server is made by now: a player's items not matched yet is no reason to call the whole move failed.
                try { await UuidMigration.RunAsync(s, r.AllowCracked, log); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    log.Report(e.Message);
                    log.Report("Players would start with empty pockets for now. Before anyone joins, open the Friends page and change \"Let TLauncher players in\" twice, there and back. HostPilot matches everyone's items then.");
                }
            }
            foreach (var n in notes) log.Report(n);
            log.Report("Moved in. Start the server, look around, and only then close the old one.");
            return s.Id;
        }
        finally
        {
            if (done)
            {
                lock (Moves) Moves.Remove(r.Id);
                Delete(move.Dir);
            }
            else
            {
                // Part of the files may have moved already: then they can't be used again.
                if (dir != null) { Delete(dir); lock (Moves) Moves.Remove(r.Id); Delete(move.Dir); }
                move.Busy = false;
            }
        }
    }

    static string Family(string type) => type is "paper" or "purpur" ? "plugins" : type;

    /// <summary>
    /// Settings that are about how the server plays, with the values that make sense. Nothing about the network, remote
    /// control, passwords or the old host's folders comes along.
    /// </summary>
    static readonly Dictionary<string, string> Settings = new()
    {
        ["difficulty"] = "peaceful|easy|normal|hard", ["gamemode"] = "survival|creative|adventure|spectator", ["force-gamemode"] = "true|false", ["hardcore"] = "true|false",
        ["pvp"] = "true|false", ["allow-nether"] = "true|false", ["allow-flight"] = "true|false", ["spawn-monsters"] = "true|false", ["spawn-animals"] = "true|false", ["spawn-npcs"] = "true|false",
        ["generate-structures"] = "true|false", ["enable-command-block"] = "true|false", ["spawn-protection"] = @"\d{1,4}", ["max-players"] = @"\d{1,4}", ["max-world-size"] = @"\d{1,8}",
        ["player-idle-timeout"] = @"\d{1,5}", ["level-type"] = @"[a-z0-9_:\\.]{1,64}", ["level-seed"] = @"[^\p{C}]{1,64}", ["motd"] = @"[^\n\r]{1,200}",
        ["resource-pack"] = @"https://[^\s\p{C}]{1,400}", ["resource-pack-sha1"] = "[0-9a-fA-F]{40}", ["require-resource-pack"] = "true|false",
    };

    /// <summary>Moves the unpacked files into the new server's folder. Returns what the host should know.</summary>
    static List<string> Place(Waiting move, Request r, string dir, bool same)
    {
        var notes = new List<string>();
        var (server, found) = (At(move.Dir, move.Server), move.Found);
        var plugins = Family(r.Loader) == "plugins";
        var old = PropertiesFile.Load(Path.Combine(server, "server.properties")).All();

        if (same && found.AddonDir is { } addonDir)
        {
            var world = found.Worlds.Find(w => w.Folder == r.World)!;
            var fits = plugins || world.McVersion == null || world.McVersion == r.McVersion; // mods are made for one Minecraft version
            Directory.CreateDirectory(Path.Combine(dir, addonDir));
            var off = new List<string>();
            foreach (var a in found.Addons)
            {
                var on = fits && (a.Known || r.TurnOnUnknown) || a.File.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                if (!on) off.Add(a.File);
                Files.MoveOver(Path.Combine(server, addonDir, a.File), Path.Combine(dir, addonDir, on ? a.File : a.File + ".disabled"));
            }
            if (off.Count > 0)
                notes.Add(fits ? $"Switched off until you've checked them, because Modrinth doesn't know these files: {string.Join(", ", off)}. Turn on the ones you trust on the {(plugins ? "Plugins" : "Mods")} page."
                    : $"The mods are for Minecraft {world.McVersion}, so they're switched off. Get their {r.McVersion} versions on the Mods page.");
            foreach (var d in plugins ? new[] { "plugins", "config" } : ["config", "defaultconfigs"]) MoveAll(Path.Combine(server, d), Path.Combine(dir, d));
            if (plugins)
                foreach (var f in new[] { "bukkit.yml", "spigot.yml", "paper.yml", "purpur.yml", "commands.yml", "permissions.yml" })
                    if (File.Exists(Path.Combine(server, f))) Files.MoveOver(Path.Combine(server, f), Path.Combine(dir, f));
            if (plugins) notes.AddRange(Tame(dir));
        }
        else if (found.Addons.Count > 0) notes.Add($"The {found.AddonDir} from the {found.Was} server don't run on {ServerTypes.Get(r.Loader).Name}, so they stayed behind.");

        // Paper keeps the Nether and End beside the world. Where plain Minecraft has them, every server type finds them.
        var from = At(move.Dir, r.World);
        foreach (var (suffix, inside) in Dimensions)
            if (r.World.Length > 0 && Directory.Exists(Path.Combine(from + suffix, inside)) && !Directory.Exists(Path.Combine(from, inside)))
                Files.Move(Path.Combine(from + suffix, inside), Path.Combine(from, inside));
        Files.Move(from, Path.Combine(dir, "world"));
        // Plugins like Multiverse have worlds of their own beside the main one.
        if (plugins && same)
            foreach (var w in found.Worlds.Where(w => w.Folder != r.World && w.Folder.Length > 0))
            {
                var to = Path.Combine(dir, Path.GetFileName(w.Folder));
                if (!Directory.Exists(to)) Files.Move(At(move.Dir, w.Folder), to);
            }

        foreach (var f in new[] { "whitelist.json", "banned-players.json", "banned-ips.json", "usercache.json" }.Concat(r.KeepOps ? ["ops.json"] : []))
            if (List(Path.Combine(server, f)).Count > 0) Files.MoveOver(Path.Combine(server, f), Path.Combine(dir, f));
        if (File.Exists(Path.Combine(server, "server-icon.png"))) Files.MoveOver(Path.Combine(server, "server-icon.png"), Path.Combine(dir, "server-icon.png"));

        var props = PropertiesFile.Load(Path.Combine(dir, "server.properties"));
        foreach (var (key, allowed) in Settings)
            if (old.TryGetValue(key, out var v) && Regex.IsMatch(v, $"^(?:{allowed})$")) props.Set(key, v);
        if (old.GetValueOrDefault("white-list") == "true" && File.Exists(Path.Combine(dir, "whitelist.json"))) props.Set("white-list", "true");
        props.Save(Path.Combine(dir, "server.properties"));
        return notes;
    }

    static void MoveAll(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            if (f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue; // the ones that come along were moved already
            var dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            Files.MoveOver(f, dest);
        }
    }

    // YAML that could hide a key from the patterns below: quoted or odd keys, anchors, inline maps. Servers don't write these files that way.
    [GeneratedRegex(@"(?m)^\s*([""?{!&*%\[]|<<)|^---|:\s+(\{\s*[^}\s]|[&*!])|\t")]
    private static partial Regex OddYaml();

    [GeneratedRegex(@"(?m)^[^\S\n]*'?restart-script'?\s*:.*\n?")]
    private static partial Regex RestartScript();

    [GeneratedRegex(@"(?m)^(\s*'?bungeecord'?\s*:\s*)(?!false\b)\S+")]
    private static partial Regex Bungee();

    [GeneratedRegex(@"(?m)^(\s*'?velocity(?:-support)?'?\s*:\s*\n(?:\s+(?!'?enabled)\S.*\n)*?\s+'?enabled'?\s*:\s*)(?!false\b)\S+")]
    private static partial Regex Velocity();

    /// <summary>
    /// Two things in Spigot's and Paper's own settings must not come along: the script it starts when it restarts itself
    /// (that would run a command on this PC), and trust in a proxy, which believes whatever name a player is given.
    /// </summary>
    internal static List<string> Tame(string dir)
    {
        var (proxy, odd) = (false, new List<string>());
        foreach (var f in new[] { "spigot.yml", "paper.yml", Path.Combine("config", "paper-global.yml") }.Select(f => Path.Combine(dir, f)).Where(File.Exists))
        {
            var text = Regex.Replace(File.ReadAllText(f), "\r\n?|[\u0085\u2028\u2029]", "\n");
            if (OddYaml().IsMatch(text))
            {
                File.Delete(f); // the server writes a fresh one
                odd.Add(Path.GetFileName(f));
                continue;
            }
            text = RestartScript().Replace(text, "");
            var open = Velocity().Replace(Bungee().Replace(text, "$1false"), "$1false");
            proxy |= open != text;
            File.WriteAllText(f, open);
        }
        var notes = new List<string>();
        if (proxy) notes.Add("The old host sent players through a proxy (BungeeCord or Velocity). That's switched off here, because without the proxy anyone could join under any name.");
        if (odd.Count > 0) notes.Add($"HostPilot couldn't read {string.Join(" and ", odd)}, so the server starts with fresh ones.");
        return notes;
    }
}

using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// A world as a list of files, for moving it between PCs: which files belong to it, which ones are safe to take from
/// someone else, and swapping a server's world for another one whole or not at all.
/// </summary>
public static partial class WorldFiles
{
    /// <summary>One file of a world: what's in it (SHA-256) and how long it is.</summary>
    public sealed record Entry(string Hash, long Size);

    /// <summary>What a file on this PC looked like when it was last read, so unchanged files aren't read again.</summary>
    public sealed record Seen(string Hash, long Size, long Time);

    public const int MaxFiles = 300_000;
    public const long MaxFile = 5L << 30, MaxWorld = 200L << 30;

    // Nothing Minecraft writes in a world, and everything Windows would run if someone double-clicked it.
    static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".pif", ".cpl", ".sys", ".msi", ".msp", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf",
        ".wsh", ".hta", ".lnk", ".url", ".reg", ".jar", ".class", ".so", ".sh", ".application", ".appref-ms", ".gadget", ".inf", ".chm", ".library-ms", ".iso", ".vhd", ".vhdx",
    };

    [GeneratedRegex(@"^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Device();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256();

    public static bool IsHash(string? s) => s != null && Sha256().IsMatch(s);

    /// <summary>
    /// A path HostPilot will write on this PC: "world/…" with ordinary names all the way down. Never a way out of the
    /// world folder, a Windows device, a hidden second stream (a:b), a name Windows would change, or a program.
    /// </summary>
    public static bool Safe(string path)
    {
        if (path.Length is < 7 or > 220 || !path.StartsWith("world/", StringComparison.Ordinal)) return false;
        foreach (var part in path.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part[^1] is '.' or ' ' || part[0] == ' ' || Device().IsMatch(part)) return false;
            if (part.Any(c => c < 32 || "<>:\"|?*\\".Contains(c))) return false;
        }
        var name = path[(path.LastIndexOf('/') + 1)..];
        return !Programs.Contains(Path.GetExtension(name)) && name != "session.lock";
    }

    /// <summary>Refuses a list of files from another PC unless every line of it is fine.</summary>
    public static void Check(IReadOnlyDictionary<string, Entry> files)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // to Windows, World and world are the same file
        long total = 0;
        foreach (var (path, e) in files)
        {
            if (!Safe(path)) throw new InvalidOperationException("This world has a file that doesn't belong in one, so HostPilot didn't take it. Nothing was changed.");
            if (!names.Add(path) || !IsHash(e.Hash) || e.Size is < 0 or > MaxFile) throw new InvalidOperationException("This world's file list is damaged. Nothing was changed.");
            total += e.Size;
        }
        if (files.Count > MaxFiles || total > MaxWorld) throw new InvalidOperationException("This world is far bigger than any HostPilot takes. Nothing was changed.");
        if (!files.ContainsKey("world/level.dat")) throw new InvalidOperationException("That isn't a complete Minecraft world (it has no level.dat). Nothing was changed.");
    }

    /// <summary>
    /// Where a world's file is on this server. Paper kept the Nether and the End in folders beside the world; for
    /// everyone else they're inside it, and that's how a world travels.
    /// </summary>
    static string Locate(ServerInstance s, List<(string beside, string inside)> beside, string path)
    {
        var rest = path["world/".Length..];
        foreach (var (dir, inside) in beside)
            if (rest.StartsWith(inside + "/", StringComparison.Ordinal))
                return Path.Combine(dir, rest[(inside.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
        return Path.Combine(s.WorldDir, rest.Replace('/', Path.DirectorySeparatorChar));
    }

    static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };

    /// <summary>Every file of the server's world that can travel, as path → file on this PC.</summary>
    public static Dictionary<string, FileInfo> Scan(ServerInstance s)
    {
        var all = new Dictionary<string, FileInfo>(StringComparer.Ordinal);
        var beside = s.DimensionsBesideWorld();
        void Add(string dir, string prefix)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Everything))
            {
                var path = prefix + Path.GetRelativePath(dir, f.FullName).Replace('\\', '/');
                if (Safe(path)) all[path] = f;
            }
        }
        Add(s.WorldDir, "world/");
        foreach (var (dir, inside) in beside)
        {
            foreach (var stale in all.Keys.Where(k => k.StartsWith($"world/{inside}/", StringComparison.Ordinal)).ToList()) all.Remove(stale);
            Add(dir, $"world/{inside}/");
        }
        return all;
    }

    /// <summary>Reads what changed since last time and returns every file's current content hash.</summary>
    public static Dictionary<string, Seen> Read(Dictionary<string, FileInfo> files, IReadOnlyDictionary<string, Seen>? before, CancellationToken ct = default)
    {
        var now = new System.Collections.Concurrent.ConcurrentDictionary<string, Seen>(StringComparer.Ordinal);
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, f =>
        {
            var (size, time) = (f.Value.Length, f.Value.LastWriteTimeUtc.Ticks);
            now[f.Key] = before?.GetValueOrDefault(f.Key) is { } b && b.Size == size && b.Time == time ? b : new(StorageFiles.Hash(f.Value.FullName), size, time);
        });
        return new(now, StringComparer.Ordinal);
    }

    // ---------- swapping the world ----------

    static string Work(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "world-swap");
    sealed record Journal(List<string> Added);

    /// <summary>
    /// Makes the server's world exactly the given files. fetched holds the content of every file this PC doesn't have yet,
    /// named by hash and already checked. Only changed files move. If anything goes wrong everything moves back, and if
    /// the PC loses power halfway, <see cref="Recover"/> puts it back the next time.
    /// </summary>
    public static void Swap(ServerInstance s, IReadOnlyDictionary<string, Entry> want, IReadOnlyDictionary<string, Seen> have, string fetched)
    {
        Recover(s);
        var beside = s.DimensionsBesideWorld();
        var put = want.Where(w => have.GetValueOrDefault(w.Key)?.Hash != w.Value.Hash).ToList();
        var gone = have.Keys.Where(k => !want.ContainsKey(k)).Concat(put.Select(p => p.Key).Where(have.ContainsKey)).ToList();
        if (put.Count == 0 && gone.Count == 0) return;
        foreach (var p in put)
            if (!File.Exists(Path.Combine(fetched, p.Value.Hash))) throw new IOException("Part of the world hasn't arrived. Nothing was changed.");

        var old = Path.Combine(Work(s), "old");
        Directory.CreateDirectory(old);
        // Only files that are new here: undoing deletes them, and one that takes another's place goes away by moving the old one back.
        var known = new HashSet<string>(have.Keys, StringComparer.OrdinalIgnoreCase);
        Json.Write(Path.Combine(Work(s), "journal.json"), new Journal(put.Select(p => p.Key).Where(p => !known.Contains(p)).ToList()));
        try
        {
            foreach (var path in gone)
            {
                var aside = Path.Combine(old, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                Files.MoveOver(Locate(s, beside, path), aside);
            }
            foreach (var (path, e) in put)
            {
                var to = Locate(s, beside, path);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(Path.Combine(fetched, e.Hash), to, true); // a copy: two files can have the same content
            }
        }
        catch
        {
            Recover(s);
            throw;
        }
        Files.MoveOver(Path.Combine(Work(s), "journal.json"), Path.Combine(Work(s), "done.json")); // from here on it's the new world
        Files.TryDeleteFolder(Work(s));
    }

    /// <summary>Undoes a swap that didn't finish. Does nothing when there's none.</summary>
    public static void Recover(ServerInstance s)
    {
        var journal = Path.Combine(Work(s), "journal.json");
        if (File.Exists(journal))
        {
            var beside = s.DimensionsBesideWorld();
            foreach (var added in (Json.Read<Journal>(journal)?.Added ?? []).Where(Safe).Select(p => Locate(s, beside, p)))
                if (File.Exists(added)) File.Delete(added);
            var old = Path.Combine(Work(s), "old");
            foreach (var f in Directory.Exists(old) ? Directory.GetFiles(old, "*", SearchOption.AllDirectories) : [])
            {
                var path = Path.GetRelativePath(old, f).Replace('\\', '/');
                if (!Safe(path)) continue;
                var to = Locate(s, beside, path);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                Files.MoveOver(f, to);
            }
            File.Delete(journal);
        }
        Files.TryDeleteFolder(Work(s));
    }
}

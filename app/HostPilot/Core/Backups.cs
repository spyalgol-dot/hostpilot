using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// Backups of a server (world, mods, configs; not the re-downloadable libraries), safe to take while it runs:
/// saving is paused and flushed first. Restoring always takes a backup of the current state first, and only touches
/// the server's files once the whole backup has been unpacked and checked.
/// A second copy can go to another folder (a synced cloud folder, a USB stick, another PC): see <see cref="CopyDir"/>.
/// A backup is a list in a <see cref="BackupStore"/>, which keeps what didn't change once, or a whole .zip.
/// </summary>
public static class Backups
{
    static readonly string[] Skip = ["libraries", "versions", "logs", "crash-reports", ".hostpilot", "cache", ".fabric"];

    public static string Dir(ServerInstance s) => Path.Combine(Paths.Backups, s.Id);

    /// <summary>Where second copies go; null when that's off. The PC's name keeps two PCs that share a cloud folder apart.</summary>
    public static string? CopyDir(ServerInstance s) =>
        string.IsNullOrWhiteSpace(s.Config.BackupCopyTo) ? null
            : Path.Combine(s.Config.BackupCopyTo, "HostPilot backups", Environment.MachineName, s.Id);

    /// <summary>One backup: on this PC, in the second place, or both.</summary>
    /// <param name="Size">What it holds once it's back. A small backup takes far less room than that.</param>
    /// <param name="Tested">When HostPilot last read all of it and found it whole.</param>
    public sealed record Backup(string File, long Size, DateTime Time, bool Here, bool Copied, bool Small, bool Locked, DateTime? Tested, string? Problem);

    static List<FileInfo> Zips(string? dir) =>
        dir != null && Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles().Where(f => f.Extension is ".zip" or BackupStore.Extension).ToList() : [];

    /// <summary>The name says when, to the second; the file's own time decides between two in one second.</summary>
    internal static IOrderedEnumerable<FileInfo> NewestFirst(IEnumerable<FileInfo> files) =>
        files.OrderByDescending(f => f.Name[..Math.Min(15, f.Name.Length)], StringComparer.Ordinal).ThenByDescending(f => f.LastWriteTimeUtc);

    static bool Small(string file) => file.EndsWith(BackupStore.Extension, StringComparison.Ordinal);

    /// <summary>Newest first. A second place that's gone or slow (an unplugged drive, a sleeping PC) only leaves its copies out.</summary>
    public static async Task<List<Backup>> ListAsync(ServerInstance s)
    {
        var here = Zips(Dir(s)).ToDictionary(f => f.Name);
        Dictionary<string, FileInfo> copies = [];
        if (CopyDir(s) is { } dir)
            try { copies = await Task.Run(() => Zips(dir).ToDictionary(f => f.Name)).WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException) { }
        var facts = Facts(s);
        return NewestFirst(here.Keys.Union(copies.Keys).Select(name => here.GetValueOrDefault(name) ?? copies[name]))
            .Select(f =>
            {
                var name = f.Name;
                var about = facts.GetValueOrDefault(name);
                return new Backup(name, about?.Size ?? f.Length, f.LastWriteTime, here.ContainsKey(name), copies.ContainsKey(name), Small(name),
                    about?.Locked ?? false, about?.Tested, about?.Problem);
            }).ToList();
    }

    /// <summary>Room all backups on this PC take together.</summary>
    public static long Room(ServerInstance s) => !Directory.Exists(Dir(s)) ? 0
        : Zips(Dir(s)).Sum(f => f.Length) + new DirectoryInfo(Path.Combine(Dir(s), "packs")) switch { { Exists: true } d => d.GetFiles().Sum(f => f.Length), _ => 0 };

    /// <summary>What HostPilot knows about a backup without opening it (backups.json beside them).</summary>
    internal sealed class Fact
    {
        public long? Size { get; set; }
        public bool Locked { get; set; }
        public DateTime? Tested { get; set; }
        public string? Problem { get; set; }
        /// <summary>Files another program held, so this backup hasn't got them (whole).</summary>
        public List<string>? Missed { get; set; }
    }

    static readonly object FactsGate = new();
    static string FactsFile(ServerInstance s) => Path.Combine(Dir(s), "backups.json");

    internal static Dictionary<string, Fact> Facts(ServerInstance s)
    {
        lock (FactsGate) return Json.ReadOrSetAside<Dictionary<string, Fact>>(FactsFile(s)) ?? [];
    }

    internal static void Note(ServerInstance s, string file, Action<Fact> change)
    {
        lock (FactsGate)
        {
            var all = Facts(s);
            if (!all.TryGetValue(file, out var fact)) all[file] = fact = new();
            change(fact);
            foreach (var old in all.Keys.Where(k => k != file && !File.Exists(Path.Combine(Dir(s), k))).ToList()) all.Remove(old);
            Json.Write(FactsFile(s), all);
        }
    }

    /// <summary>The key for reading a backup in a folder: only locked ones need one.</summary>
    internal static byte[]? KeyFor(ServerInstance s, string path) => !Small(path) || !BackupStore.IsLocked(path) ? null
        : BackupLock.Key(s.Id) ?? throw new InvalidOperationException("This backup is locked, and its key isn't on this PC any more. Type the password under \"Lock backups\" first.");

    /// <summary>When the newest backup on this PC was made.</summary>
    public static DateTime? Newest(string id)
    {
        var all = Zips(Path.Combine(Paths.Backups, id));
        return all.Count == 0 ? null : all.Max(f => f.LastWriteTime);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Folder, DateTime? Newest)> Seen = new();
    /// <summary>The same, but the folder is only read again once something in it came or went: it's asked for with every server summary.</summary>
    public static DateTime? NewestSeen(string id)
    {
        var folder = Directory.GetLastWriteTimeUtc(Path.Combine(Paths.Backups, id)); // a date in 1601 while there is none
        if (Seen.TryGetValue(id, out var seen) && seen.Folder == folder) return seen.Newest;
        var newest = Newest(id);
        Seen[id] = (folder, newest);
        return newest;
    }

    /// <summary>Locks new backups with a password, or stops doing that. Backups that are already there stay as they are.</summary>
    public static void SetLock(ServerInstance s, string? password)
    {
        if (string.IsNullOrEmpty(password)) { s.UpdateConfig(c => c.BackupLocked = false); return; }
        BackupLock.Set(s.Id, Dir(s), password);
        s.UpdateConfig(c => c.BackupLocked = true);
    }

    public static Task<string> CreateAsync(ServerInstance s, string reason, IProgress<string>? log = null, CancellationToken ct = default) =>
        CreateAsync(s, reason, log, null, ct);

    /// <param name="keep">A backup that mustn't be cleaned up to make room for this one (the one being restored).</param>
    static async Task<string> CreateAsync(ServerInstance s, string reason, IProgress<string>? log, string? keep, CancellationToken ct)
    {
        if (!s.IsMinecraft && s.Game.SaveDir == null)
            throw new InvalidOperationException($"{s.Game.Name} keeps its saves outside the server folder and makes its own autosaves.");
        string file;
        // One at a time: the first of two to finish would switch saving back on while the other is still reading the world.
        await s.BackupGate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Dir(s));
            var key = s.Config.BackupLocked ? BackupLock.Key(s.Id)
                ?? throw new InvalidOperationException("Backups are locked, but the key isn't on this PC any more. Type the password again under \"Lock backups\".") : null;
            var small = s.Config.SmallBackups || key != null;
            var (name, kind) = ($"{DateTime.Now:yyyyMMdd-HHmmss}-{reason}", small ? BackupStore.Extension : ".zip");
            file = Path.Combine(Dir(s), name + kind);
            for (var n = 2; File.Exists(file); n++) file = Path.Combine(Dir(s), $"{name}-{n}{kind}");
            // Minecraft pauses saving for a clean copy. Other games write their saves in one go, so a copy taken while
            // they run is the last save (the game's own save files are what backups keep there, not the multi-GB game).
            var live = s.State == ServerState.Running && s.IsMinecraft;
            try
            {
                if (live)
                {
                    await s.SendAsync("save-off");
                    await s.SendAsync("save-all flush"); // answers once everything is on the disk
                }
                log?.Report("Saving…");
                List<string> missed;
                if (small) missed = await Task.Run(() => new BackupStore(Dir(s), key).Create(file, Files(s), ct), ct);
                else
                {
                    missed = await Task.Run(() => Zip(s, file + ".part", ct), ct);
                    Core.Files.MoveOver(file + ".part", file);
                }
                if (missed.Count > 0) Note(s, Path.GetFileName(file), f => f.Missed = missed);
                if (missed.Count > 0)
                    log?.Report($"Left out {missed.Count} file{(missed.Count == 1 ? "" : "s")} another program was using: {string.Join(", ", missed.Take(5))}{(missed.Count > 5 ? "…" : "")}");
            }
            catch
            {
                File.Delete(file + ".part"); // a full disk must not keep half a backup too
                throw;
            }
            finally
            {
                if (live) await SaveOnAsync(s);
            }
            if (small)
            {
                var made = BackupStore.Read(file, key);
                Note(s, Path.GetFileName(file), f => (f.Size, f.Locked) = (made.Files.Sum(x => x.Size), key != null));
                log?.Report($"{Bytes(made.Files.Sum(x => x.Size))} backed up, and only {Bytes(made.Added)} of it was new.");
            }
            Prune(Dir(s), s.Config.BackupKeep, keep);
            await CleanAsync(s, ct);
        }
        finally { s.BackupGate.Release(); }
        log?.Report($"Backed up to {Path.GetFileName(file)}.");
        await CopyAsync(s, log, ct);
        return file;
    }

    static string Bytes(long n) => n >= 1L << 30 ? $"{n / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, n >> 20)} MB";

    /// <summary>Pieces no backup needs any more. The backup itself is done, so trouble here waits for the next one.</summary>
    static async Task CleanAsync(ServerInstance s, CancellationToken ct)
    {
        if (!s.CopyGate.Wait(0, CancellationToken.None)) return; // being copied to the second place right now
        try
        {
            await Task.Run(() =>
            {
                new BackupStore(Dir(s), null).Clean(true, ct);
                if (BackupLock.Key(s.Id) is { } key) new BackupStore(Dir(s), key).Clean(true, ct);
            }, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        finally { s.CopyGate.Release(); }
    }

    /// <summary>Everything a backup holds, with its path from the server's folder.</summary>
    static IEnumerable<(string path, string rel)> Files(ServerInstance s)
    {
        var from = s.IsMinecraft ? s.Dir : s.WorldDir;
        Directory.CreateDirectory(from);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(s.Dir, f);
            var top = rel.Split(Path.DirectorySeparatorChar)[0];
            if (Skip.Contains(top) || rel.EndsWith("session.lock") || rel.EndsWith(".part") || rel == ".hostpilot.pid") continue;
            if (top == rel && rel.EndsWith(".jar")) continue; // server/launcher jars: re-downloadable, and restore never removes them
            yield return (f, rel.Replace('\\', '/'));
        }
    }

    /// <summary>Zips the server; returns the files that couldn't be read because something holds them.</summary>
    static List<string> Zip(ServerInstance s, string to, CancellationToken ct)
    {
        var missed = new List<string>();
        using var zip = ZipFile.Open(to, ZipArchiveMode.Create);
        foreach (var (f, rel) in Files(s))
        {
            ct.ThrowIfCancellationRequested();
            FileStream src;
            // Files the server holds exclusively (rare) or that vanished since the folder was listed.
            try { src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(f)) missed.Add(rel);
                continue;
            }
            using (src)
            {
                // A database locks its file without closing it to others: it opens, and then can't be read.
                var buffer = new byte[1 << 17];
                int n;
                try { n = src.Read(buffer); }
                catch (IOException) { missed.Add(rel); continue; }
                using var dst = zip.CreateEntry(rel, CompressionLevel.Fastest).Open();
                while (n > 0)
                {
                    dst.Write(buffer, 0, n);
                    try { n = src.Read(buffer); }
                    catch (IOException) { missed.Add(rel); break; } // half of it: a restore keeps the one that's there
                }
            }
        }
        return missed;
    }

    static void Prune(string dir, int count, string? keep = null)
    {
        foreach (var old in NewestFirst(Zips(dir).Where(f => f.Name != keep)).Skip(Math.Max(1, count)).ToList())
            try { old.Delete(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* being copied or read right now: gone after the next backup */ }
    }

    // ---------- the second copy ----------

    /// <summary>
    /// Copies the backups the second place doesn't have yet (this one, and any made while the drive was unplugged) and
    /// checks each one arrived whole. A copy that fails never fails the backup itself: the problem goes to the console
    /// and the Backups card, and the next backup tries again.
    /// </summary>
    static async Task CopyAsync(ServerInstance s, IProgress<string>? log, CancellationToken ct)
    {
        if (CopyDir(s) is not { } dir) return;
        await s.CopyGate.WaitAsync(ct);
        try
        {
            // Never make the folder the host picked: an unplugged E: or a missing share must not become a new local folder.
            if (!Directory.Exists(s.Config.BackupCopyTo)) throw new IOException($"{s.Config.BackupCopyTo} isn't there. Is the drive plugged in?");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(dir);
                BackupLock.Bring(Dir(s), dir);
                // The pieces first, then the lists that need them: a copy that stops halfway never looks complete.
                var packs = new DirectoryInfo(Path.Combine(Dir(s), "packs"));
                foreach (var pack in packs.Exists ? packs.GetFiles("*.pack").OrderBy(f => f.Name).ToArray() : [])
                {
                    var to = new FileInfo(Path.Combine(dir, "packs", pack.Name));
                    if (to.Exists && to.Length == pack.Length) continue;
                    log?.Report($"Copying {Bytes(pack.Length)} to {s.Config.BackupCopyTo}…");
                    Directory.CreateDirectory(to.DirectoryName!);
                    CopyChecked(pack.FullName, to.FullName, ct);
                }
                var there = Zips(dir).ToDictionary(f => f.Name, f => f.Length);
                foreach (var file in Zips(Dir(s)).Where(f => there.GetValueOrDefault(f.Name, -1) != f.Length).OrderBy(f => f.Name))
                {
                    log?.Report($"Copying {file.Name} to {s.Config.BackupCopyTo}…");
                    CopyChecked(file.FullName, Path.Combine(dir, file.Name), ct);
                }
                Prune(dir, s.Config.BackupKeep);
                new BackupStore(dir, null).Clean(false, ct);
                if (BackupLock.Key(s.Id) is { } key) new BackupStore(dir, key).Clean(false, ct);
            }, ct);
            s.BackupCopyProblem = null;
            Notices.Over($"copy:{s.Id}");
            log?.Report("The second copy is there too, checked.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            s.BackupCopyProblem = e.Message;
            log?.Report($"Couldn't make the second copy: {e.Message} The backup on this PC is fine.");
            s.AppendLog([$"[HostPilot] The backup is saved on this PC, but the second copy failed: {e.Message}"]);
            Notices.CopyFailed(s, e.Message);
        }
        finally { s.CopyGate.Release(); }
    }

    /// <summary>Copies to a .part file, reads it back and compares, then gives it its name: a cut-off copy never looks like a good one.</summary>
    internal static void CopyChecked(string from, string to, CancellationToken ct = default)
    {
        var part = to + ".part";
        try
        {
            string sent;
            using (var src = File.OpenRead(from))
            using (var dst = File.Create(part))
            {
                var free = Free(to);
                if (free < src.Length) throw new IOException($"There's {free >> 20} MB free there and the backup is {src.Length >> 20} MB.");
                using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 20];
                for (int n; (n = src.Read(buffer)) > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.AppendData(buffer, 0, n);
                    dst.Write(buffer, 0, n);
                }
                dst.Flush(true);
                sent = Convert.ToHexString(sha.GetHashAndReset());
            }
            using (var back = File.OpenRead(part))
                if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(back)) != sent)
                    throw new IOException("The copy came out different from the backup. That drive may be failing.");
            Core.Files.MoveOver(part, to);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Free bytes where a path is; unknown (a network share) counts as enough.</summary>
    static long Free(string path)
    {
        try { return new DriveInfo(Core.Files.DriveOf(path)!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return long.MaxValue; }
    }

    /// <summary>Sets (or clears) the second place, after checking HostPilot can write there.</summary>
    public static void SetCopyTo(ServerInstance s, string? folder)
    {
        folder = folder?.Trim().Trim('"');
        if (string.IsNullOrEmpty(folder))
        {
            s.UpdateConfig(c => c.BackupCopyTo = null);
            s.BackupCopyProblem = null;
            return;
        }
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidOperationException(@"Give the whole path, like E:\ or C:\Users\you\OneDrive.");
        folder = Path.GetFullPath(folder);
        if (!Directory.Exists(folder)) throw new InvalidOperationException($"{folder} isn't there. Pick a folder that already exists.");
        if (Inside(folder, Paths.Root)) throw new InvalidOperationException("That's inside HostPilot's own folder, where the first copy already is. Pick another drive or a cloud folder.");
        try
        {
            var test = Path.Combine(folder, $"hostpilot-test-{Guid.NewGuid():n}.tmp");
            File.WriteAllText(test, "");
            File.Delete(test);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"HostPilot can't write there: {e.Message}"); }
        s.UpdateConfig(c => c.BackupCopyTo = folder);
        s.BackupCopyProblem = null;
    }

    internal static bool Inside(string path, string folder)
    {
        static string End(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)) + Path.DirectorySeparatorChar;
        return End(path).StartsWith(End(folder), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Brings the second place up to date now, and says so when it can't.</summary>
    public static async Task CopyNowAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        await CopyAsync(s, log, ct);
        if (s.BackupCopyProblem is { } problem) throw new InvalidOperationException(problem);
    }

    // ---------- restoring ----------

    public static async Task RestoreAsync(ServerInstance s, string file, IProgress<string> log, CancellationToken ct = default)
    {
        using var _ = s.Exclusive("restoring a backup");
        var path = Find(s, file);

        // Unpacked beside the server first: a damaged backup is found out while the current world is still in place.
        var work = Work(s);
        var fresh = Path.Combine(work, "new");
        Recover(s);
        if (Directory.Exists(work)) Directory.Delete(work, true);
        try
        {
            log.Report("Unpacking and checking the backup…");
            await ReadAsync(s, () => Unpack(path, KeyFor(s, path), fresh, null, ct), ct);
            var kept = await Task.Run(() => KeepMissed(s, file, fresh), ct);
            if (kept.Count > 0) log.Report($"Not in that backup, so these stay as they are now: {string.Join(", ", kept.Take(5))}{(kept.Count > 5 ? "…" : "")}");
            log.Report("Backing up the current state first…");
            await CreateAsync(s, "before-restore", null, file, ct);
            log.Report("Restoring…");
            await Task.Run(() => PutBack(s, fresh), CancellationToken.None);
        }
        finally
        {
            if (!File.Exists(Moving(s))) Core.Files.TryDeleteFolder(work); // leftovers are cleared by the next restore
        }
        log.Report("Restored.");
    }

    /// <summary>Where a backup is: on this PC, or only in the second place.</summary>
    internal static string Find(ServerInstance s, string file)
    {
        if (Path.GetFileName(file) == file && (file.EndsWith(".zip") || Small(file)))
            foreach (var dir in new[] { Dir(s), CopyDir(s) })
                if (dir != null && File.Exists(Path.Combine(dir, file))) return Path.Combine(dir, file);
        throw new InvalidOperationException("That backup doesn't exist.");
    }

    /// <summary>Reads a backup while no other one is being made or cleaned up.</summary>
    internal static async Task ReadAsync(ServerInstance s, Action read, CancellationToken ct)
    {
        await s.BackupGate.WaitAsync(ct);
        try { await Task.Run(read, ct); }
        finally { s.BackupGate.Release(); }
    }

    /// <summary>Puts a backup's files in a folder, every one checked on the way.</summary>
    /// <param name="want">Which files, by their path in the backup; null for all.</param>
    internal static void Unpack(string backup, byte[]? key, string to, Func<string, bool>? want, CancellationToken ct)
    {
        var root = Path.GetFullPath(to) + Path.DirectorySeparatorChar;
        try
        {
            if (Small(backup))
            {
                var list = BackupStore.Read(backup, key);
                if (list.Files.Count == 0) throw new InvalidDataException();
                string? At(BackupStore.Entry e) => Path.GetFullPath(Path.Combine(to, e.Path)) is var p && p.StartsWith(root) ? p : null;
                var files = list.Files.Where(e => At(e) != null && want?.Invoke(e.Path) != false).ToList();
                new BackupStore(Path.GetDirectoryName(backup)!, key).Extract(files, e =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(At(e)!)!);
                    return File.Create(At(e)!);
                }, ct);
                foreach (var e in files) File.SetLastWriteTimeUtc(At(e)!, e.Time);
                return;
            }
            using var zip = ZipFile.OpenRead(backup);
            if (zip.Entries.Count == 0) throw new InvalidDataException();
            foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith('/') && want?.Invoke(e.FullName) != false))
            {
                ct.ThrowIfCancellationRequested();
                var dest = Path.GetFullPath(Path.Combine(to, e.FullName));
                if (!dest.StartsWith(root)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using (var src = e.Open())
                using (var dst = File.Create(dest))
                    if (Crc.Copy(src, dst) != e.Crc32) throw new InvalidDataException();
                File.SetLastWriteTime(dest, e.LastWriteTime.LocalDateTime);
            }
        }
        catch (InvalidDataException) { throw new InvalidOperationException("That backup is damaged, so nothing was changed. Pick another one."); }
    }

    /// <summary>
    /// Swaps in what the backup has: whole folders (world, mods, config), so nothing newer is left mixed in, and single
    /// files. If anything fails on the way, everything goes back to how it was.
    /// </summary>
    static void PutBack(ServerInstance s, string fresh)
    {
        var old = Path.Combine(Work(s), "old");
        // Other games: only their save folder, never the game itself.
        var items = s.IsMinecraft
            ? Directory.EnumerateFileSystemEntries(fresh).Select(p => Path.GetFileName(p)!)
                .Where(n => !Skip.Contains(n) && n is not (ServerConfig.FileName or ".hostpilot.pid")).ToList() // HostPilot's own settings stay as they are now
            : new[] { Path.GetRelativePath(s.Dir, s.WorldDir) }.Where(d => Directory.Exists(Path.Combine(fresh, d))).ToList();
        // Paper keeps the Nether and End beside the world: the ones from now don't belong with the world from then.
        if (s.IsMinecraft && items.Contains(Path.GetFileName(s.WorldDir)))
            items = items.Union(s.DimensionsBesideWorld().Select(d => Path.GetFileName(Path.GetDirectoryName(d.beside))!)).ToList();
        // Written down first: when the PC goes off in the middle, the next start knows what to put back.
        Json.Write(Moving(s), items.Select(i => new Moved(i, Path.Exists(Path.Combine(s.Dir, i)))).ToList());
        try
        {
            foreach (var item in items)
            {
                Move(Path.Combine(s.Dir, item), Path.Combine(old, item));
                Move(Path.Combine(fresh, item), Path.Combine(s.Dir, item));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Recover(s);
            throw new InvalidOperationException($"Couldn't restore: {e.Message} Everything is back to how it was. Close any program that has the server's files open, then try again.");
        }
        Core.Files.MoveOver(Moving(s), Moving(s) + ".done"); // from here on it's the restored one
    }

    static string Work(ServerInstance s) => Path.Combine(s.Dir, ".hostpilot", "restore");
    static string Moving(ServerInstance s) => Path.Combine(Work(s), "moving.json");
    /// <param name="Had">The server had this one before the restore, so it's either still in its place or set aside.</param>
    sealed record Moved(string Item, bool Had);

    static void Move(string from, string to)
    {
        for (var tries = 1; ; tries++)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (Directory.Exists(from)) Core.Files.Move(from, to);
                else if (File.Exists(from)) Core.Files.Move(from, to);
                return;
            }
            catch (Exception e) when (tries < 6 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50 * tries); } // a virus scanner looking at it
    }

    /// <summary>Undoes a restore that didn't finish, also one the PC was switched off in. Nothing is deleted until everything is back.</summary>
    internal static void Recover(ServerInstance s)
    {
        if (!File.Exists(Moving(s))) return;
        var (fresh, old) = (Path.Combine(Work(s), "new"), Path.Combine(Work(s), "old"));
        try
        {
            foreach (var (item, had) in Json.Read<List<Moved>>(Moving(s)) ?? [])
            {
                var (here, aside, back) = (Path.Combine(s.Dir, item), Path.Combine(old, item), Path.Combine(fresh, item));
                if (had && !Path.Exists(aside)) continue; // this one never left
                if (Path.Exists(here) && !Path.Exists(back)) Move(here, back);
                Move(aside, here);
            }
            File.Delete(Moving(s));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"A restore stopped halfway and HostPilot can't put everything back yet: {e.Message} Nothing is lost. Close any program that has the server's files open, then try again.");
        }
        Core.Files.TryDeleteFolder(Work(s));
    }

    /// <summary>Files the backup couldn't read then: the ones from now go along, so restoring its folder doesn't lose them.</summary>
    static List<string> KeepMissed(ServerInstance s, string file, string fresh)
    {
        var kept = new List<string>();
        foreach (var rel in Facts(s).GetValueOrDefault(file)?.Missed ?? [])
        {
            var (now, to) = (Path.GetFullPath(Path.Combine(s.Dir, rel)), Path.Combine(fresh, rel));
            if (!Inside(now, s.Dir)) continue;
            if (File.Exists(to)) File.Delete(to); // half a file
            if (!File.Exists(now)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(now, to);
            kept.Add(rel);
        }
        return kept;
    }

    // ---------- world tools ----------

    /// <summary>Deletes the Nether or End (it regenerates on next visit). 26.x and older folder layouts.</summary>
    public static async Task ResetDimensionAsync(ServerInstance s, string dim, IProgress<string> log)
    {
        using var _ = s.Exclusive($"resetting the {dim}");
        var (modern, legacy) = dim switch
        {
            "nether" => ("the_nether", "DIM-1"),
            "end" => ("the_end", "DIM1"),
            _ => throw new InvalidOperationException("Only the Nether or the End can be reset."),
        };
        log.Report("Backing up first…");
        await CreateAsync(s, $"before-reset-{dim}", null);
        foreach (var d in new[] { Path.Combine(s.WorldDir, "dimensions", "minecraft", modern), Path.Combine(s.WorldDir, legacy) }
                     .Concat(s.DimensionsBesideWorld().Where(d => d.inside == legacy).Select(d => d.beside)))
            if (Directory.Exists(d)) Directory.Delete(d, true);
        log.Report($"The {dim} will regenerate the next time someone goes there.");
    }

    /// <summary>Lets Minecraft save again. If the connection just broke it's tried until it works: nothing is worse than a world that quietly stopped saving.</summary>
    internal static async Task SaveOnAsync(ServerInstance s)
    {
        try { await s.SendAsync("save-on"); }
        catch (Exception x) when (x is InvalidOperationException or IOException)
        {
            _ = Task.Run(async () =>
            {
                for (var i = 0; i < 60 && s.State == ServerState.Running; i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5));
                    try { await s.SendAsync("save-on"); return; } catch (Exception e) when (e is InvalidOperationException or IOException) { }
                }
            });
        }
    }

    /// <summary>Zips just the world folder for sharing; returns the folder it's in.</summary>
    public static async Task<string> ExportWorldAsync(ServerInstance s, IProgress<string> log)
    {
        var dir = Path.Combine(Paths.Root, "exports");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{s.Id}-world-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        await s.BackupGate.WaitAsync(); // a backup that ends in the middle would let Minecraft write again
        var live = s.State == ServerState.Running && s.IsMinecraft;
        try
        {
            if (live) { await s.SendAsync("save-off"); await s.SendAsync("save-all flush"); }
            await Task.Run(() =>
            {
                using var zip = ZipFile.Open(file + ".part", ZipArchiveMode.Create);
                var world = Path.GetFileName(s.WorldDir);
                // Laid out the way plain Minecraft does, so the .zip opens in singleplayer and on any server.
                foreach (var (from, to) in s.DimensionsBesideWorld().Select(d => (d.beside, $"{world}/{d.inside}")).Prepend((s.WorldDir, world)))
                foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                {
                    if (f.EndsWith("session.lock")) continue;
                    using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var dst = zip.CreateEntry($"{to}/{Path.GetRelativePath(from, f).Replace('\\', '/')}").Open();
                    src.CopyTo(dst);
                }
            });
            Core.Files.MoveOver(file + ".part", file);
        }
        catch
        {
            try { File.Delete(file + ".part"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        finally
        {
            if (live) await SaveOnAsync(s);
            s.BackupGate.Release();
        }
        log.Report($"Saved {Path.GetFileName(file)}.");
        return dir;
    }
}

/// <summary>The checksum every .zip entry carries; .NET reads it but doesn't compare it when unpacking.</summary>
static class Crc
{
    static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
    {
        var c = (uint)i;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>Copies a stream and returns the CRC-32 of what went through.</summary>
    public static uint Copy(Stream from, Stream to)
    {
        var crc = uint.MaxValue;
        var buffer = new byte[1 << 17];
        for (int n; (n = from.Read(buffer)) > 0;)
        {
            to.Write(buffer, 0, n);
            for (var i = 0; i < n; i++) crc = Table[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
        }
        return ~crc;
    }
}

using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// Zip backups of a server (world, mods, configs; not the re-downloadable libraries), safe to take while it runs:
/// saving is paused and flushed first. Restoring always takes a backup of the current state first, and only touches
/// the server's files once the whole backup has been unpacked and checked.
/// A second copy can go to another folder (a synced cloud folder, a USB stick, another PC): see <see cref="CopyDir"/>.
/// ponytail: full copies every time, add de-duplication if backups get big.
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
    public sealed record Backup(string File, long Size, DateTime Time, bool Here, bool Copied);

    static List<FileInfo> Zips(string? dir) =>
        dir != null && Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles("*.zip").ToList() : [];

    /// <summary>Newest first. A second place that's gone or slow (an unplugged drive, a sleeping PC) only leaves its copies out.</summary>
    public static async Task<List<Backup>> ListAsync(ServerInstance s)
    {
        var here = Zips(Dir(s)).ToDictionary(f => f.Name);
        Dictionary<string, FileInfo> copies = [];
        if (CopyDir(s) is { } dir)
            try { copies = await Task.Run(() => Zips(dir).ToDictionary(f => f.Name)).WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException) { }
        return here.Keys.Union(copies.Keys).OrderDescending()
            .Select(name =>
            {
                var f = here.GetValueOrDefault(name) ?? copies[name];
                return new Backup(name, f.Length, f.LastWriteTime, here.ContainsKey(name), copies.ContainsKey(name));
            }).ToList();
    }

    /// <summary>When the newest backup on this PC was made.</summary>
    public static DateTime? Newest(string id)
    {
        var all = Zips(Path.Combine(Paths.Backups, id));
        return all.Count == 0 ? null : all.Max(f => f.LastWriteTime);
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
            file = Path.Combine(Dir(s), $"{DateTime.Now:yyyyMMdd-HHmmss}-{reason}.zip");
            for (var n = 2; File.Exists(file); n++) file = Path.Combine(Dir(s), $"{DateTime.Now:yyyyMMdd-HHmmss}-{reason}-{n}.zip");
            // Minecraft pauses saving for a clean copy. Other games write their saves in one go, so a copy taken while
            // they run is the last save (the game's own save files are what backups keep there, not the multi-GB game).
            var live = s.State == ServerState.Running && s.IsMinecraft;
            if (live)
            {
                await s.SendAsync("save-off");
                await s.SendAsync("save-all flush");
            }
            try
            {
                log?.Report("Zipping…");
                var missed = await Task.Run(() => Zip(s, file + ".part", ct), ct);
                File.Move(file + ".part", file);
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
                if (live) await s.SendAsync("save-on");
            }
            Prune(Dir(s), s.Config.BackupKeep, keep);
        }
        finally { s.BackupGate.Release(); }
        log?.Report($"Backed up to {Path.GetFileName(file)}.");
        await CopyAsync(s, log, ct);
        return file;
    }

    /// <summary>Zips the server; returns the files that couldn't be read because something holds them.</summary>
    static List<string> Zip(ServerInstance s, string to, CancellationToken ct)
    {
        var missed = new List<string>();
        using var zip = ZipFile.Open(to, ZipArchiveMode.Create);
        var from = s.IsMinecraft ? s.Dir : s.WorldDir;
        Directory.CreateDirectory(from);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(s.Dir, f);
            var top = rel.Split(Path.DirectorySeparatorChar)[0];
            if (Skip.Contains(top) || rel.EndsWith("session.lock") || rel.EndsWith(".part") || rel == ".hostpilot.pid") continue;
            if (top == rel && rel.EndsWith(".jar")) continue; // server/launcher jars: re-downloadable, and restore never removes them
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
                using var dst = zip.CreateEntry(rel.Replace('\\', '/'), CompressionLevel.Fastest).Open();
                src.CopyTo(dst);
            }
        }
        return missed;
    }

    static void Prune(string dir, int count, string? keep = null)
    {
        var all = Zips(dir).Select(f => f.FullName).Order().Where(f => Path.GetFileName(f) != keep).ToList();
        foreach (var old in all.Take(Math.Max(0, all.Count - Math.Max(1, count)))) File.Delete(old);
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
                var there = Zips(dir).ToDictionary(f => f.Name, f => f.Length);
                foreach (var file in Zips(Dir(s)).Where(f => there.GetValueOrDefault(f.Name, -1) != f.Length).OrderBy(f => f.Name))
                {
                    log?.Report($"Copying {file.Name} to {s.Config.BackupCopyTo}…");
                    CopyChecked(file.FullName, Path.Combine(dir, file.Name), ct);
                }
                Prune(dir, s.Config.BackupKeep);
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
            File.Move(part, to, true);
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
        try { return new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace; }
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
        if (Path.GetFileName(file) != file || !file.EndsWith(".zip")) throw new InvalidOperationException("That backup doesn't exist.");
        var path = Path.Combine(Dir(s), file);
        if (!File.Exists(path) && CopyDir(s) is { } copies) path = Path.Combine(copies, file);
        if (!File.Exists(path)) throw new InvalidOperationException("That backup doesn't exist.");

        // Unpacked beside the server first: a damaged backup is found out while the current world is still in place.
        var work = Path.Combine(s.Dir, ".hostpilot", "restore");
        var fresh = Path.Combine(work, "new");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        try
        {
            log.Report("Unpacking and checking the backup…");
            await Task.Run(() => Unpack(path, fresh, ct), ct);
            log.Report("Backing up the current state first…");
            await CreateAsync(s, "before-restore", null, file, ct);
            log.Report("Restoring…");
            await Task.Run(() => PutBack(s, fresh, Path.Combine(work, "old")), CancellationToken.None);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* leftovers: cleared by the next restore */ }
        }
        log.Report("Restored.");
    }

    static void Unpack(string zipFile, string to, CancellationToken ct)
    {
        var root = Path.GetFullPath(to) + Path.DirectorySeparatorChar;
        try
        {
            using var zip = ZipFile.OpenRead(zipFile);
            if (zip.Entries.Count == 0) throw new InvalidDataException();
            foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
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
    static void PutBack(ServerInstance s, string fresh, string old)
    {
        // Other games: only their save folder, never the game itself.
        var items = s.IsMinecraft
            ? Directory.EnumerateFileSystemEntries(fresh).Select(p => Path.GetFileName(p)!)
                .Where(n => !Skip.Contains(n) && n is not (ServerConfig.FileName or ".hostpilot.pid")).ToList() // HostPilot's own settings stay as they are now
            : new[] { Path.GetRelativePath(s.Dir, s.WorldDir) }.Where(d => Directory.Exists(Path.Combine(fresh, d))).ToList();
        // Paper keeps the Nether and End beside the world: the ones from now don't belong with the world from then.
        if (s.IsMinecraft && items.Contains(Path.GetFileName(s.WorldDir)))
            items = items.Union(s.DimensionsBesideWorld().Select(d => Path.GetFileName(Path.GetDirectoryName(d.beside))!)).ToList();
        var done = new List<string>();
        try
        {
            foreach (var item in items)
            {
                done.Add(item);
                Move(Path.Combine(s.Dir, item), Path.Combine(old, item));
                Move(Path.Combine(fresh, item), Path.Combine(s.Dir, item));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var item in done)
            {
                if (!Path.Exists(Path.Combine(old, item)) && Path.Exists(Path.Combine(fresh, item))) continue; // this one never left
                Move(Path.Combine(s.Dir, item), Path.Combine(fresh, item));
                Move(Path.Combine(old, item), Path.Combine(s.Dir, item));
            }
            throw new InvalidOperationException($"Couldn't restore: {e.Message} Everything is back to how it was. Close any program that has the server's files open, then try again.");
        }

        static void Move(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (Directory.Exists(from)) Directory.Move(from, to);
            else if (File.Exists(from)) File.Move(from, to);
        }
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

    /// <summary>Zips just the world folder for sharing; returns the folder it's in.</summary>
    public static async Task<string> ExportWorldAsync(ServerInstance s, IProgress<string> log)
    {
        var dir = Path.Combine(Paths.Root, "exports");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{s.Id}-world-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        var live = s.State == ServerState.Running;
        if (live) { await s.SendAsync("save-off"); await s.SendAsync("save-all flush"); }
        try
        {
            await Task.Run(() =>
            {
                using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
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
        }
        finally
        {
            if (live) await s.SendAsync("save-on");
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

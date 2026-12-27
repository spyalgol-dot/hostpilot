using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// Things to do with a backup besides restoring it: read all of it to see that it's whole, save it as a .zip, or turn it
/// into a server of its own. The last one also brings a server back on another PC, straight from a second copy.
/// </summary>
public static class BackupTools
{
    // ---------- is it any good? ----------

    /// <summary>
    /// Reads every byte of a backup and looks at the world in it: Minecraft's own file must open, and every region
    /// file must be complete. Notes the answer beside the backup. Returns what's wrong, or null.
    /// </summary>
    public static async Task<string?> TestAsync(ServerInstance s, string file, IProgress<string>? log = null, CancellationToken ct = default)
    {
        var path = Backups.Find(s, file);
        string? problem = null;
        await Backups.ReadAsync(s, () =>
        {
            log?.Report("Reading the whole backup…");
            var key = Backups.KeyFor(s, path);
            var work = Path.Combine(Paths.Cache, $"backup-test-{Guid.NewGuid():n}");
            try { problem = Look(path, key, s.IsMinecraft && File.Exists(Path.Combine(s.WorldDir, "level.dat")) ? Path.GetFileName(s.WorldDir) : null, work, ct); }
            finally { Files.TryDeleteFolder(work); }
        }, ct);
        Backups.Note(s, file, f => (f.Tested, f.Problem) = (DateTime.UtcNow, problem));
        log?.Report(problem ?? "It's whole, and the world in it opens.");
        return problem;
    }

    static string? Look(string path, byte[]? key, string? world, string work, CancellationToken ct)
    {
        var bad = 0;
        var level = false;
        try
        {
            void Check(string rel, long size, Stream content)
            {
                if (rel.EndsWith(".mca", StringComparison.Ordinal) && size > 0 && !Region.Complete(content, size)) bad++;
                else content.CopyTo(Stream.Null);
            }
            if (path.EndsWith(".zip"))
            {
                using var zip = ZipFile.OpenRead(path);
                if (zip.Entries.Count == 0) return "It's empty.";
                foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
                {
                    ct.ThrowIfCancellationRequested();
                    using (var src = e.Open())
                        if (Crc.Copy(src, Stream.Null) != e.Crc32) throw new InvalidDataException();
                    if (e.FullName.EndsWith(".mca")) using (var again = e.Open()) Check(e.FullName, e.Length, again);
                }
            }
            else
            {
                var list = BackupStore.Read(path, key);
                if (list.Files.Count == 0) return "It's empty.";
                using var region = new MemoryStream();
                BackupStore.Entry? last = null;
                void Done()
                {
                    if (last == null || !last.Path.EndsWith(".mca")) return;
                    region.Position = 0;
                    Check(last.Path, last.Size, region);
                }
                new BackupStore(Path.GetDirectoryName(path)!, key).Extract(list.Files, e =>
                {
                    Done();
                    last = e;
                    region.SetLength(0);
                    return e.Path.EndsWith(".mca") ? new Keep(region) : null;
                }, ct);
                Done();
            }
            if (world != null)
            {
                Backups.Unpack(path, key, work, p => p == $"{world}/level.dat", ct);
                level = File.Exists(Path.Combine(work, world, "level.dat"));
                if (level && LevelDat.Read(Path.Combine(work, world)).McVersion == null) return "The world's own file (level.dat) doesn't open.";
            }
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
        {
            try { if (!path.EndsWith(".zip")) new BackupStore(Path.GetDirectoryName(path)!, key).Distrust(BackupStore.Read(path, key).Files, ct); }
            catch (Exception x) when (x is InvalidDataException or IOException or UnauthorizedAccessException) { } // the list itself is damaged
            return "Part of it is damaged, so it can't be restored.";
        }
        catch (EndOfStreamException) { return "Part of it is missing, so it can't be restored."; }
        if (world != null && !level) return "There's no world in it. Was the server ever started?";
        return bad == 0 ? null : $"{bad} part{(bad == 1 ? "" : "s")} of the world map {(bad == 1 ? "is" : "are")} incomplete. The rest is fine.";
    }

    /// <summary>Lets a memory stream outlive the reader that fills it.</summary>
    sealed class Keep(MemoryStream to) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => to.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => to.Write(buffer);
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => to.Length;
        public override long Position { get => to.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Once a week the newest backup is read back by itself; a bad one is told before it's needed.</summary>
    public static async Task WeeklyAsync(ServerInstance s, CancellationToken ct = default)
    {
        if (Backups.Facts(s).Values.Max(f => f.Tested) > DateTime.UtcNow.AddDays(-7)) return;
        var newest = (await Backups.ListAsync(s)).FirstOrDefault(b => b.Here);
        if (newest == null || await TestAsync(s, newest.File, null, ct) is not { } problem) return;
        s.AppendLog([$"[HostPilot] The newest backup has a problem: {problem} Make a new one on the Backups page."]);
        Notices.BackupFailed(s, problem);
    }

    // ---------- as a .zip ----------

    /// <summary>Any backup as an ordinary .zip, to open without HostPilot or take to another host. Returns its folder.</summary>
    public static async Task<string> ToZipAsync(string path, byte[]? key, string name, IProgress<string> log, CancellationToken ct = default)
    {
        var dir = Path.Combine(Paths.Root, "exports");
        Directory.CreateDirectory(dir);
        var to = Path.Combine(dir, $"{name}-{Path.GetFileNameWithoutExtension(path)}.zip");
        log.Report("Writing the .zip…");
        await Task.Run(() =>
        {
            if (path.EndsWith(".zip"))
            {
                File.Copy(path, to, true);
                File.SetLastWriteTimeUtc(to, DateTime.UtcNow); // the copy keeps the backup's own date, and TakeAway looks for the newest
                return;
            }
            try
            {
                File.Delete(to + ".part"); // left by a PC that was switched off meanwhile
                var list = BackupStore.Read(path, key);
                using (var zip = ZipFile.Open(to + ".part", ZipArchiveMode.Create))
                    new BackupStore(Path.GetDirectoryName(path)!, key).Extract(list.Files, e => zip.CreateEntry(e.Path, CompressionLevel.Fastest).Open(), ct);
                Files.MoveOver(to + ".part", to);
            }
            catch (InvalidDataException) { throw new InvalidOperationException("That backup is damaged. Pick another one."); }
            finally { File.Delete(to + ".part"); }
        }, ct);
        log.Report($"Saved {Path.GetFileName(to)}. It isn't locked, whoever has the file can open it.");
        return dir;
    }

    // ---------- as a server ----------

    /// <summary>A server's backups found in a folder, also one another PC made.</summary>
    /// <param name="Dir">The folder they're in.</param>
    public sealed record Found(string Dir, string Pc, string Server, string File, DateTime Time, int Count, bool Locked);

    /// <summary>Looks for "HostPilot backups" in the places this PC has, or in the folder the host typed.</summary>
    public static async Task<List<Found>> FindAsync(string? folder)
    {
        folder = folder?.Trim().Trim('"');
        if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) throw new InvalidOperationException($"{folder} isn't there. Is the drive plugged in?");
        var roots = string.IsNullOrEmpty(folder) ? (await OtherPlaces.FindAsync()).Select(p => p.Path).ToList() : [folder];
        try
        {
            return await Task.Run(() => roots.SelectMany(Look).DistinctBy(f => f.Dir, StringComparer.OrdinalIgnoreCase).OrderByDescending(f => f.Time).ToList())
                .WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException) { throw new InvalidOperationException("That place takes too long to answer. Is it awake and online?"); }

        static List<Found> Look(string root)
        {
            // The place itself, "HostPilot backups" in it, one PC's folder, or one server's.
            var found = new List<Found>();
            void Try(string dir)
            {
                var all = Backups.NewestFirst(new DirectoryInfo(dir).GetFiles().Where(f => f.Extension is ".zip" or BackupStore.Extension && f.Name.Length > 16 && f.Name[8] == '-' && f.Name[15] == '-'))
                    .ToList();
                if (all.Count == 0) return;
                found.Add(new(dir, Path.GetFileName(Path.GetDirectoryName(dir)) ?? "", Path.GetFileName(dir), all[0].Name, all[0].LastWriteTime, all.Count,
                    all[0].Extension == BackupStore.Extension && BackupStore.IsLocked(all[0].FullName)));
            }
            try
            {
                var inside = Path.Combine(root, "HostPilot backups");
                var from = Directory.Exists(inside) ? inside : root;
                Try(from);
                if (from == inside || Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) == "HostPilot backups" || found.Count == 0)
                    foreach (var pc in Directory.GetDirectories(from).Take(200))
                    {
                        Try(pc);
                        foreach (var server in Directory.GetDirectories(pc).Take(200)) Try(server);
                    }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return found;
        }
    }

    /// <summary>The backup file and its key, for a folder <see cref="FindAsync"/> found.</summary>
    public static (string path, byte[]? key) Open(string dir, string file, string? password)
    {
        if (Path.GetFileName(file) != file || !Path.IsPathFullyQualified(dir) || Path.GetExtension(file) is not (".zip" or BackupStore.Extension) || !File.Exists(Path.Combine(dir, file)))
            throw new InvalidOperationException("That backup isn't there any more.");
        var path = Path.Combine(dir, file);
        return (path, Path.GetExtension(file) == BackupStore.Extension && BackupStore.IsLocked(path) ? BackupLock.Open(dir, password) : null);
    }

    /// <summary>How a server's program is put in; swappable so tests don't download Minecraft.</summary>
    internal static Func<ServerConfig, string, IProgress<string>, CancellationToken, Task<ServerTypes.Installed>> Install =
        (c, dir, log, ct) => ServerTypes.InstallAsync(c.Loader, c.McVersion, c.LoaderVersion, dir, log, ct);

    /// <summary>A new server with everything the backup holds. The server it came from, if it's here, stays as it is.</summary>
    public static async Task<string> ToServerAsync(ServerManager mgr, string path, byte[]? key, string name, IProgress<string> log, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Give the server a name.");
        if (mgr.All.Any(x => string.Equals(x.Config.Name, name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("You already have a server with that name.");
        var dir = Paths.NewServerDir(name);
        try
        {
            log.Report("Unpacking and checking the backup…");
            await Task.Run(() => Backups.Unpack(path, key, dir, null, ct), ct);
            var c = File.Exists(Path.Combine(dir, ServerConfig.FileName)) ? ServerConfig.Load(dir)
                : throw new InvalidOperationException("Only a Minecraft backup holds a whole server. Save this one as a .zip instead: it has the game's save folder in it.");
            if (c.Game != Games.Minecraft || ServerTypes.Find(c.Loader) == null) throw new InvalidOperationException("This HostPilot doesn't know that kind of server. Update HostPilot first.");
            log.Report("Getting the server's program…");
            var stage = Path.Combine(dir, ".hostpilot", "program");
            Directory.CreateDirectory(stage);
            var installed = await Install(c, stage, log, ct);
            foreach (var item in Directory.GetFileSystemEntries(stage))
            {
                var to = Path.Combine(dir, Path.GetFileName(item));
                if (!Path.Exists(to)) Files.Move(item, to); // the host's own files stay
            }
            Files.TryDeleteFolder(stage);
            (c.LoaderVersion, c.LaunchArgs) = (installed.Version, installed.LaunchArgs);
            c.JavaPath = null; // it was for the old server, maybe on another PC
            if (c.BackupCopyTo != null && !Directory.Exists(c.BackupCopyTo)) c.BackupCopyTo = null;
            c.BackupLocked = false; // the lock belongs to the old server's backups
            var here = mgr.All.Any(x => string.Equals(x.Id, Path.GetFileName(Path.GetDirectoryName(path)), StringComparison.OrdinalIgnoreCase));
            ServerCopy.Settle(c, dir, name, mgr.FreePort(c.Game), here ? c.Name : null, fromBackup: true);
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        var made = mgr.Add(dir);
        log.Report($"{name} is ready, on port {made.Ports[0].port}. It's off: look at its settings, then start it.");
        return made.Id;
    }
}

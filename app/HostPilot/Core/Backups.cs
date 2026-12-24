using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// Zip backups of a server (world, mods, configs; not the re-downloadable libraries), safe to take while it runs:
/// saving is paused and flushed first. Restoring always takes a backup of the current state first.
/// ponytail: full copies every time, add de-duplication if backups get big.
/// </summary>
public static class Backups
{
    static readonly string[] Skip = ["libraries", "versions", "logs", "crash-reports", ".hostpilot", "cache", ".fabric"];

    public static string Dir(ServerInstance s) => Path.Combine(Paths.Backups, s.Id);

    public static List<object> List(ServerInstance s) =>
        Directory.Exists(Dir(s))
            ? Directory.GetFiles(Dir(s), "*.zip").OrderDescending()
                .Select(f => (object)new { file = Path.GetFileName(f), size = new FileInfo(f).Length, time = File.GetLastWriteTime(f) }).ToList()
            : [];

    public static async Task<string> CreateAsync(ServerInstance s, string reason, IProgress<string>? log = null, CancellationToken ct = default)
    {
        if (!s.IsMinecraft && s.Game.SaveDir == null)
            throw new InvalidOperationException($"{s.Game.Name} keeps its saves outside the server folder and makes its own autosaves.");
        Directory.CreateDirectory(Dir(s));
        var file = Path.Combine(Dir(s), $"{DateTime.Now:yyyyMMdd-HHmmss}-{reason}.zip");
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
            await Task.Run(() =>
            {
                using var zip = ZipFile.Open(file + ".part", ZipArchiveMode.Create);
                var from = s.IsMinecraft ? s.Dir : s.WorldDir;
                Directory.CreateDirectory(from);
                foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(s.Dir, f);
                    var top = rel.Split(Path.DirectorySeparatorChar)[0];
                    if (Skip.Contains(top) || rel.EndsWith("session.lock") || rel.EndsWith(".part")) continue;
                    if (top == rel && rel.EndsWith(".jar")) continue; // server/launcher jars: re-downloadable, and restore never removes them
                    try
                    {
                        using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var dst = zip.CreateEntry(rel.Replace('\\', '/'), CompressionLevel.Fastest).Open();
                        src.CopyTo(dst);
                    }
                    catch (IOException) { /* a file the server holds exclusively (rare): skip it */ }
                }
            }, ct);
            File.Move(file + ".part", file);
        }
        finally
        {
            if (live) await s.SendAsync("save-on");
        }
        Prune(s);
        log?.Report($"Backed up to {Path.GetFileName(file)}.");
        return file;
    }

    static void Prune(ServerInstance s)
    {
        var all = Directory.GetFiles(Dir(s), "*.zip").Order().ToList();
        foreach (var old in all.Take(Math.Max(0, all.Count - Math.Max(1, s.Config.BackupKeep)))) File.Delete(old);
    }

    public static async Task RestoreAsync(ServerInstance s, string file, IProgress<string> log, CancellationToken ct = default)
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        var path = Path.Combine(Dir(s), file);
        if (Path.GetFileName(file) != file || !File.Exists(path)) throw new InvalidOperationException("That backup doesn't exist.");
        log.Report("Backing up the current state first…");
        await CreateAsync(s, "before-restore", null, ct);
        using var zip = ZipFile.OpenRead(path);
        var tops = zip.Entries.Select(e => e.FullName.Split('/')[0]).Distinct().ToList();
        // Replace whole folders the backup has (world, mods, config) so nothing newer is left mixed in.
        // Other games: only their save folder, never the game itself.
        if (!s.IsMinecraft)
        {
            if (Directory.Exists(s.WorldDir)) Directory.Delete(s.WorldDir, true);
        }
        else
            foreach (var top in tops.Where(t => Directory.Exists(Path.Combine(s.Dir, t)) && !Skip.Contains(t)))
                Directory.Delete(Path.Combine(s.Dir, top), true);
        log.Report("Restoring…");
        var root = Path.GetFullPath(s.Dir) + Path.DirectorySeparatorChar;
        foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            var dest = Path.GetFullPath(Path.Combine(s.Dir, e.FullName));
            if (!dest.StartsWith(root)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
        }
        log.Report("Restored.");
    }

    // ---------- world tools ----------

    /// <summary>Deletes the Nether or End (it regenerates on next visit). 26.x and older folder layouts.</summary>
    public static async Task ResetDimensionAsync(ServerInstance s, string dim, IProgress<string> log)
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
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

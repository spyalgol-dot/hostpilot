using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// Replace a server's world with a singleplayer world from this PC (the launchers' saves folders are only
/// ever read) or with an uploaded .zip. The current world is backed up first, so it can always come back.
/// </summary>
public static class WorldImport
{
    public sealed record Save(string Path, string Name, string Launcher, DateTime Played, bool HasIcon);

    /// <summary>Saves folders of the launchers people use: vanilla and TLauncher share .minecraft.</summary>
    static IEnumerable<(string Launcher, string Dir)> Roots()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return ("Minecraft / TLauncher", System.IO.Path.Combine(appData, ".minecraft", "saves"));
        foreach (var (launcher, instances, inner) in new[]
        {
            ("CurseForge", System.IO.Path.Combine(home, "curseforge", "minecraft", "Instances"), ""),
            ("Modrinth", System.IO.Path.Combine(appData, "ModrinthApp", "profiles"), ""),
            ("Prism", System.IO.Path.Combine(appData, "PrismLauncher", "instances"), ".minecraft"),
        })
        {
            if (!Directory.Exists(instances)) continue;
            foreach (var inst in Directory.GetDirectories(instances))
                yield return ($"{launcher}: {System.IO.Path.GetFileName(inst)}", System.IO.Path.Combine(inst, inner, "saves"));
        }
    }

    public static List<Save> List() =>
        Roots().Where(r => Directory.Exists(r.Dir))
            .SelectMany(r => Directory.GetDirectories(r.Dir)
                .Where(d => File.Exists(System.IO.Path.Combine(d, "level.dat")))
                .Select(d => new Save(d, System.IO.Path.GetFileName(d), r.Launcher,
                    File.GetLastWriteTime(System.IO.Path.Combine(d, "level.dat")), File.Exists(System.IO.Path.Combine(d, "icon.png")))))
            .OrderByDescending(s => s.Played).ToList();

    /// <summary>Only folders <see cref="List"/> would show: the panel can't point the import (or icon) anywhere else.</summary>
    public static string Known(string path) =>
        List().FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase))?.Path
        ?? throw new InvalidOperationException("That world isn't in a launcher's saves folder any more.");

    public static async Task FromFolderAsync(ServerInstance s, string folder, IProgress<string> log)
    {
        var src = Known(folder);
        await ReplaceAsync(s, log, dest => Copy(src, dest));
    }

    public static async Task FromZipAsync(ServerInstance s, string zipFile, IProgress<string> log)
    {
        var tmp = System.IO.Path.Combine(Paths.Cache, "world-import-" + Guid.NewGuid().ToString("n"));
        try
        {
            log.Report("Unpacking…");
            await Task.Run(() => ZipFile.ExtractToDirectory(zipFile, tmp)); // .NET refuses entries that point outside tmp
            // The world is wherever level.dat is: the zip's top, or one folder down ("MyWorld/level.dat").
            var root = Directory.EnumerateFiles(tmp, "level.dat", SearchOption.AllDirectories)
                .Select(System.IO.Path.GetDirectoryName).OrderBy(d => d!.Length).FirstOrDefault()
                ?? throw new InvalidOperationException("That .zip has no Minecraft world in it (no level.dat).");
            // A world from a Paper or Spigot server has its Nether and End in folders beside it: put them where plain
            // Minecraft keeps them. Every server type finds them there (Paper moves them out again by itself).
            foreach (var (suffix, inside) in new[] { ("_nether", "DIM-1"), ("_the_end", "DIM1") })
            {
                var (from, to) = (System.IO.Path.Combine(root + suffix, inside), System.IO.Path.Combine(root!, inside));
                if (root != tmp && Directory.Exists(from) && !Directory.Exists(to)) Directory.Move(from, to);
            }
            await ReplaceAsync(s, log, dest => Directory.Move(root!, dest));
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            File.Delete(zipFile);
        }
    }

    static async Task ReplaceAsync(ServerInstance s, IProgress<string> log, Action<string> putWorldAt)
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        log.Report("Backing up the current world first…");
        await Backups.CreateAsync(s, "before-import");
        var world = s.WorldDir;
        if (Directory.Exists(world)) Directory.Delete(world, true);
        foreach (var (beside, _) in s.DimensionsBesideWorld()) Directory.Delete(beside, true); // the old world's Nether and End
        log.Report("Copying the world in…");
        await Task.Run(() => putWorldAt(world));
        File.Delete(System.IO.Path.Combine(world, "session.lock"));
        log.Report("World imported. Start the server to play it (older worlds are upgraded on the first start).");
    }

    internal static void Copy(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (f.EndsWith("session.lock")) continue;
            // ReadWrite share: the world may be open in the game right now.
            using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = File.Create(System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, f)));
            src.CopyTo(dst);
        }
    }
}

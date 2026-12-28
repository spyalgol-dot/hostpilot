namespace HostPilot.Core;

/// <summary>
/// A throwaway copy of a server to try something risky on: the same program, mods and settings, but no world, no
/// scripts and none of its ties to the outside. It shows in the list while it's there, and is deleted afterwards.
/// </summary>
public sealed class Trial : IAsyncDisposable
{
    static readonly string[] Leave = [".hostpilot", ".hostpilot.pid", ServerConfig.FileName, "logs", "crash-reports", "cache", "hostpilot-scripts", "backups", "simplebackups", "dynmap", "bluemap"];
    /// <summary>Bigger files that aren't mods are maps and databases: a try makes its own.</summary>
    const long Big = 64L << 20;
    const string World = "world";

    readonly ServerManager _mgr;
    /// <summary>The copy itself.</summary>
    public ServerInstance Copy { get; }

    Trial(ServerManager mgr, ServerInstance copy) => (_mgr, Copy) = (mgr, copy);

    public static async Task<Trial> MakeAsync(ServerManager mgr, ServerInstance s, IProgress<string> log, CancellationToken ct)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("This works for Minecraft servers.");
        var name = $"{s.Config.Name} (test copy)";
        if (mgr.All.Any(x => x.Config.Trial && x.Config.CopyOf == s.Config.Name)) throw new InvalidOperationException("HostPilot is already testing a copy of this server. Try again when that's done.");
        log.Report("Making a copy without the world…");
        var files = Files(s).ToList();
        var (size, free) = (files.Sum(f => f.Length), new DriveInfo(Path.GetFullPath(Paths.Servers)).AvailableFreeSpace);
        if (size + (2L << 30) > free) throw new InvalidOperationException($"The test copy needs {size / 1e9 + 2:0.0} GB and the drive has {free / 1e9:0.0} GB free. Make some room first.");
        var dir = Paths.NewServerDir(name);
        try
        {
            await Task.Run(() =>
            {
                foreach (var f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var to = Path.Combine(dir, Path.GetRelativePath(s.Dir, f.FullName));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    try { f.CopyTo(to, true); }
                    catch (IOException) when (s.IsRunning && f.Extension != ".jar") { } // a file the running server keeps to itself
                }
            }, ct);
            var c = ServerConfig.Load(s.Dir);
            ServerCopy.Settle(c, dir, name, mgr.FreePort(s.Config.Game), s.Config.Name);
            (c.Trial, c.AutoRestart, c.SleepAfterMinutes, c.BackupEveryHours, c.ResetMapOnStart, c.StoryNotes, c.StoryTeller) = (true, false, 0, 0, false, false, null);
            c.Save(dir);
            var props = PropertiesFile.Load(Path.Combine(dir, "server.properties"));
            props.Set("level-name", World); // never a path that leads back to the real one
            props.Save(Path.Combine(dir, "server.properties"));
            var copy = mgr.Add(dir);
            Lobby.Leave(copy);
            return new(mgr, copy);
        }
        catch
        {
            Core.Files.TryDeleteFolder(dir);
            throw;
        }
    }

    /// <summary>What to copy: no worlds (folders with a level.dat), no big data, and no links to other places.</summary>
    internal static IEnumerable<FileInfo> Files(ServerInstance s)
    {
        var world = Path.GetFullPath(s.WorldDir);
        return new DirectoryInfo(s.Dir).EnumerateFileSystemInfos()
            .Where(e => !Leave.Contains(e.Name, StringComparer.OrdinalIgnoreCase) && (e.Attributes & FileAttributes.ReparsePoint) == 0
                        && !IsWorld(e.FullName) && !e.FullName.Equals(world, StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => e is DirectoryInfo d
                ? d.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                : new[] { (FileInfo)e }.AsEnumerable())
            .Where(f => (f.Length < Big || f.Extension == ".jar") && !f.FullName.StartsWith(world + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    static bool IsWorld(string dir) => File.Exists(Path.Combine(dir, "level.dat")) || Directory.Exists(Path.Combine(dir, "region")) || Directory.Exists(Path.Combine(dir, "DIM-1")) || Directory.Exists(Path.Combine(dir, "DIM1"));

    /// <summary>Starts the copy on a world of its own, and turns it off again.</summary>
    public async Task<SafeChange.Outcome> TryAsync(CancellationToken ct)
    {
        // A world made with other mods would be a reason of its own to crash.
        foreach (var d in new[] { World, World + "_nether", World + "_the_end", "logs", "crash-reports" }) Core.Files.TryDeleteFolder(Path.Combine(Copy.Dir, d));
        try { return await SafeChange.TryStart(Copy, ct); }
        finally { await Copy.StopAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        await Copy.StopAsync();
        _mgr.Discard(Copy.Id);
    }
}

using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// A second server exactly like this one, to try things on: same world, mods and settings, its own folder and port.
/// What ties the first one to the outside (its public address, a shared world, console keys) stays with the first.
/// </summary>
public static class ServerCopy
{
    static readonly string[] Leave = [".hostpilot", ".hostpilot.pid", ServerConfig.FileName, "logs", "crash-reports", "cache"];

    /// <param name="world">A world folder the copy gets instead of the server's own (an old season).</param>
    public static async Task<string> RunAsync(ServerManager mgr, ServerInstance s, string? name, IProgress<string> log, CancellationToken ct = default, string? world = null)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0) throw new InvalidOperationException("Give the copy a name.");
        if (!s.IsMinecraft && !Games.SafeText(name)) throw new InvalidOperationException("Use up to 64 characters without quotes (\") in the name.");
        if (mgr.All.Any(x => string.Equals(x.Config.Name, name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("You already have a server with that name.");
        string dir;
        using (s.Exclusive("being copied")) // a world that's being written to doesn't copy in one piece
        {
            var files = Files(s.Dir).Select(f => (file: f, to: Path.GetRelativePath(s.Dir, f.FullName))).ToList();
            if (world != null)
            {
                var own = new[] { s.WorldDir, s.WorldDir + "_nether", s.WorldDir + "_the_end" }.Select(d => Path.GetRelativePath(s.Dir, d) + Path.DirectorySeparatorChar).ToList();
                files.RemoveAll(f => own.Any(d => f.to.StartsWith(d, StringComparison.OrdinalIgnoreCase)));
                files.AddRange(Files(world).Select(f => (f, Path.Combine(Path.GetRelativePath(s.Dir, s.WorldDir), Path.GetRelativePath(world, f.FullName)))));
            }
            var (size, free) = (files.Sum(f => f.file.Length), new DriveInfo(Path.GetFullPath(Paths.Servers)).AvailableFreeSpace);
            if (size + (1L << 30) > free) throw new InvalidOperationException($"The copy needs {size / 1e9:0.0} GB and the drive has {free / 1e9:0.0} GB free. Make some room first.");
            dir = Paths.NewServerDir(name);
            try
            {
                log.Report($"Copying {files.Count} files, {size / 1e9:0.0} GB…");
                await Task.Run(() =>
                {
                    var (done, next) = (0L, DateTime.UtcNow.AddSeconds(3));
                    foreach (var (f, at) in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        var to = Path.Combine(dir, at);
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        f.CopyTo(to, true);
                        done += f.Length;
                        if (DateTime.UtcNow < next) continue;
                        next = DateTime.UtcNow.AddSeconds(3);
                        log.Report($"  {done * 100 / Math.Max(1, size)}% copied…");
                    }
                }, ct);
                Settle(ServerConfig.Load(s.Dir), dir, name, mgr.FreePort(s.Config.Game), s.Config.Name);
            }
            catch
            {
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }
        var copy = mgr.Add(dir);
        Lobby.Leave(copy); // the lobby has the first one, and the copy gets a door of its own
        log.Report($"{name} is ready, on port {copy.Ports[0].port}. It's off, and {s.Config.Name} stays as it was.");
        return copy.Id;
    }

    /// <summary>
    /// "backup" or "copy" for a server that is one, else null. Ones made by hand, or by an older HostPilot, are told by
    /// their folder ("smp-backup", "smp - Copy"), unless the name itself says so already.
    /// </summary>
    public static string? Kind(string folder, ServerConfig c) =>
        c.FromBackup ? "backup" : c.CopyOf != null ? "copy"
        : Said(folder, "backups?|bak") && !Said(c.Name, "backups?|bak") ? "backup"
        : Said(folder, "copy|copie|copia|c\u00f3pia|kopie") && !Said(c.Name, "copy|copie|copia|c\u00f3pia|kopie") ? "copy" : null;

    static bool Said(string text, string words) => Regex.IsMatch(text, $@"(?<!\p{{L}})({words})(?!\p{{L}})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Everything to copy. Links to other places aren't followed: the copy must not write into them.</summary>
    static IEnumerable<FileInfo> Files(string dir) => new DirectoryInfo(dir).EnumerateFileSystemInfos()
        .Where(e => !Leave.Contains(e.Name, StringComparer.OrdinalIgnoreCase) && (e.Attributes & FileAttributes.ReparsePoint) == 0)
        .SelectMany(e => e is DirectoryInfo d
            ? d.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint })
            : new[] { (FileInfo)e }.AsEnumerable());

    /// <summary>The copy's own name, port and keys.</summary>
    /// <param name="twin">The name of the server it's a copy of; null when it takes that one's place.</param>
    /// <param name="fromBackup">It comes out of a backup, not from the server itself.</param>
    internal static void Settle(ServerConfig c, string dir, string name, int port, string? twin, bool fromBackup = false)
    {
        var was = twin ?? c.Name;
        (c.Name, c.CopyOf, c.FromBackup) = (name, twin, fromBackup);
        c.Trial = false;
        c.BackupLocked = false; // its backups start in a folder of their own, with no password on it yet
        (c.PublicAddress, c.RouterPortsOpen, c.InviteKeys, c.ExtraAddresses) = (null, false, [], []);
        // Both can be on at once, so phones, voice and the map get ports of their own.
        var used = c.ExtraPorts.Values.Append(port).ToHashSet();
        c.ExtraPorts = c.ExtraPorts.Where(e => Extras.All.Any(x => x.Id == e.Key)).ToDictionary(e => e.Key, e => Extras.FreePort(Extras.Get(e.Key), used));
        (c.LinkToken, c.ImportedFrom, c.Asleep, c.Bot) = (null, null, false, false);
        // Two servers telling one channel the same things, or both running the same timetable, is never what a copy is for.
        if (twin != null) (c.DiscordWebhook, c.Discord, c.Schedule) = (null, null, []);
        c.LobbyServers = [];
        if (c.Game == Games.Minecraft)
        {
            var file = Path.Combine(dir, "server.properties");
            var props = PropertiesFile.Load(file);
            if (props.Get("motd") is not { } motd || motd == was) props.Set("motd", name);
            props.Set("server-port", port.ToString());
            if (props.Get("query.port") != null) props.Set("query.port", port.ToString());
            props.Set("rcon.password", ""); // a new one is made at the first start
            props.Set("rcon.port", Net.FreePort(25576).ToString());
            props.Save(file);
        }
        else
        {
            c.GamePort = port;
            if (c.ConsolePort != 0) c.ConsolePort = Net.FreePort(8081);
            c.ConsoleSecret = null; // a new one is made at the first start
        }
        c.Save(dir);
    }
}

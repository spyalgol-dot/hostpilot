namespace HostPilot.Core;

public sealed record CreateRequest(string Name, string McVersion, int RamMb, int Port, bool AllowCracked, bool AcceptEula, bool Optimize = true,
    string Loader = "fabric", string? LoaderVersion = null, string? Template = null, string? Setup = null, bool Planned = false);

public sealed record GameCreateRequest(string Game, string Name, int Port, string? Password, int MaxPlayers);

/// <summary>A custom server: where its files come from ("steam" with an app ID, "folder" to copy, or "empty") and how it runs.</summary>
public sealed record CustomCreateRequest(string Name, int Port, string? Password, int MaxPlayers, string Source, int SteamAppId, string? Folder, CustomServer Custom);

/// <summary>Builds ready-to-start server folders.</summary>
public static class Creator
{
    public static async Task<string> CreateMinecraftAsync(CreateRequest r, IProgress<string> log, CancellationToken ct = default)
    {
        if (!r.AcceptEula) throw new InvalidOperationException("Tick the box to accept the Minecraft EULA first.");
        if (string.IsNullOrWhiteSpace(r.Name)) throw new InvalidOperationException("Give the server a name.");
        if (r.RamMb < 1024) throw new InvalidOperationException("Give the server at least 1 GB of RAM.");
        if (r.Port is < 1024 or > 65535) throw new InvalidOperationException("Pick a port between 1024 and 65535.");
        var type = ServerTypes.Get(r.Template == null ? r.Loader : Templates.Get(r.Template).Loader);
        // The panel only offers these versions; a modpack can ask for any.
        if (type.Id != "fabric" && !ServerTypes.Safe(type.Id, r.McVersion, await Versions.ReleasesAsync(ct)))
            throw new InvalidOperationException($"{type.Name} never fixed a serious security hole (Log4j) in Minecraft {r.McVersion}. Pick a newer version.");

        var dir = Paths.NewServerDir(r.Name);
        try
        {
            var installed = await ServerTypes.InstallAsync(type.Id, r.McVersion, r.LoaderVersion, dir, log, ct);
            if (type.AddonDir != null)
            {
                var addons = Path.Combine(dir, type.AddonDir);
                Directory.CreateDirectory(addons);
                if (r.Optimize && !type.HasPlugins) await Optimizer.InstallAsync(r.McVersion, type.Id, addons, log, ct);
            }

            var props = PropertiesFile.Parse("");
            props.Set("motd", r.Name);
            props.Set("server-port", r.Port.ToString());
            props.Set("online-mode", r.AllowCracked ? "false" : "true");
            props.Set("enforce-secure-profile", r.AllowCracked ? "false" : "true");
            props.Set("white-list", "false"); // 26.3 defaults to true; friends would be locked out
            props.Set("view-distance", "10");
            props.Set("simulation-distance", "6");
            props.Set("sync-chunk-writes", "false");
            props.Set("network-compression-threshold", "256");
            if (r.Template != null) Templates.Apply(Templates.Get(r.Template), props);
            if (r.Setup != null) SetupFile.Apply(SetupFile.Read(r.Setup), props);
            props.Save(Path.Combine(dir, "server.properties"));

            // The user ticked the EULA box in the panel; that is the acceptance written here.
            File.WriteAllText(Path.Combine(dir, "eula.txt"),
                "# Accepted in HostPilot: https://aka.ms/MinecraftEULA\neula=true\n");

            new ServerConfig
            {
                Name = r.Name.Trim(),
                McVersion = r.McVersion,
                Loader = type.Id,
                LoaderVersion = installed.Version,
                RamMb = r.RamMb,
                LaunchArgs = installed.LaunchArgs,
            }.Save(dir);
            log.Report("Server created.");
            return dir;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Downloads another game's dedicated server with SteamCMD into a new server folder.</summary>
    public static async Task<string> CreateGameAsync(GameCreateRequest r, IProgress<string> log, CancellationToken ct = default)
    {
        if (!Games.Known(r.Game) || Games.Get(r.Game).Id is Games.Minecraft or Games.Custom) throw new InvalidOperationException("Pick a game.");
        var game = Games.Get(r.Game);
        var name = r.Name?.Trim() ?? "";
        var password = string.IsNullOrEmpty(r.Password) ? null : r.Password;
        if (name.Length == 0) throw new InvalidOperationException("Give the server a name.");
        if (!Games.SafeText(name) || !Games.SafeText(password))
            throw new InvalidOperationException("Use up to 64 characters without quotes (\") in the name and password.");
        if (r.Port is < 1024 or > 65000) throw new InvalidOperationException("Pick a port between 1024 and 65000.");
        if (game.NeedsPassword && password == null) throw new InvalidOperationException($"{game.Name} needs a password.");
        var max = Math.Clamp(r.MaxPlayers, 1, game.Id == Games.Lobby ? 500 : 64);
        if (game.Check(new GameSetup("", name, r.Port, password, max, 0)) is { } problem) throw new InvalidOperationException(problem);

        var dir = Paths.NewServerDir(name);
        try
        {
            var lobby = game.Id == Games.Lobby;
            string? build = null;
            if (lobby) build = await Lobby.InstallAsync(dir, log, ct);
            else if (game.Download is { } download) await download(dir, log, ct);
            else
            {
                log.Report($"Downloading the {game.Name} dedicated server with SteamCMD. The first download can be a few GB.");
                await SteamCmd.InstallAsync(game.SteamAppId, dir, log, ct);
            }
            if (!lobby && !File.Exists(Path.Combine(dir, game.Exe.Replace('\\', Path.DirectorySeparatorChar))))
                throw new InvalidOperationException($"The download finished, but {game.Exe} isn't there. Try creating it again.");
            new ServerConfig
            {
                Name = name,
                Game = game.Id,
                GamePort = r.Port,
                GamePassword = password,
                MaxPlayers = max,
                ConsolePort = game.ConsoleOnPort ? Net.FreePort(8081) : 0,
                Loader = "",
                LoaderVersion = build,
                RamMb = lobby ? 512 : 4096,
                // No save folder of its own (Satisfactory): the game keeps its own autosaves.
                BackupEveryHours = game.SaveDir == null ? 0 : 12,
            }.Save(dir);
            log.Report("Server created.");
            return dir;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>A custom server's folder: downloaded with SteamCMD, copied from a folder the host already has, or empty.</summary>
    public static async Task<string> CreateCustomAsync(CustomCreateRequest r, IProgress<string> log, CancellationToken ct = default)
    {
        var name = r.Name?.Trim() ?? "";
        var password = string.IsNullOrEmpty(r.Password) ? null : r.Password;
        if (name.Length == 0) throw new InvalidOperationException("Give the server a name.");
        if (!Games.SafeText(name) || !Games.SafeText(password))
            throw new InvalidOperationException("Use up to 64 characters without quotes (\") in the name and password.");
        if (r.Port is < 1024 or > 65000) throw new InvalidOperationException("Pick a port between 1024 and 65000.");
        if (r.Custom == null) throw new InvalidOperationException("Say how the server runs.");
        var source = r.Source?.ToLowerInvariant();
        if (source is not ("steam" or "folder" or "empty")) throw new InvalidOperationException("Pick where the server's files come from.");
        if (source == "steam" && r.SteamAppId <= 0) throw new InvalidOperationException("Type the dedicated server's Steam app ID (a number, shown on its SteamDB page).");
        string? from = null;
        if (source == "folder")
        {
            from = Path.GetFullPath((r.Folder ?? "").Trim().Trim('"'));
            if (!Directory.Exists(from)) throw new InvalidOperationException("That folder doesn't exist. Paste the full path of the server's folder.");
            if (Path.GetPathRoot(from) is { } driveRoot && string.Equals(from.TrimEnd('\\'), driveRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Pick the server's own folder, not a whole drive.");
            // Nor a folder with HostPilot's own in it: the copy would copy itself, over and over.
            if (Backups.Inside(from, Paths.Root) || Backups.Inside(Paths.Root, from))
                throw new InvalidOperationException("That folder is already part of HostPilot. Pick the server's own folder.");
        }
        var max = Math.Clamp(r.MaxPlayers, 1, 256);

        var dir = Paths.NewServerDir(name);
        try
        {
            if (source == "steam")
            {
                log.Report($"Downloading Steam app {r.SteamAppId} with SteamCMD. Big servers take a while the first time.");
                await SteamCmd.InstallAsync(r.SteamAppId, dir, log, ct);
            }
            else if (from != null)
            {
                log.Report($"Copying {from}…");
                CopyFolder(from, dir, log, ct);
            }
            var custom = CustomServers.Validate(WithSteam(r.Custom, source == "steam" ? r.SteamAppId : 0), dir, needExe: false);
            // No program picked yet: take the likeliest one, the host can change it in Settings.
            if (custom.Exe.Length == 0 && CustomServers.Programs(dir).FirstOrDefault() is { } guess)
            {
                custom.Exe = guess;
                log.Report($"Picked {guess} to start the server. Change it in Settings, under How it starts if that's wrong.");
            }
            var cfg = new ServerConfig
            {
                Name = name,
                Game = Games.Custom,
                GamePort = r.Port,
                GamePassword = password,
                MaxPlayers = max,
                Custom = custom,
                Loader = "",
                BackupEveryHours = custom.SaveDir == null ? 0 : 12,
            };
            if (Games.For(cfg).Check(new GameSetup(dir, name, r.Port, password, max, 0)) is { } problem && custom.Exe.Length > 0)
                throw new InvalidOperationException(problem);
            cfg.Save(dir);
            log.Report(custom.Exe.Length > 0 ? "Server created." : "Server created. Add its files on the Files page, then pick the program in Settings.");
            return dir;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    static CustomServer WithSteam(CustomServer c, int appId)
    {
        c.SteamAppId = appId;
        return c;
    }

    static void CopyFolder(string from, string to, IProgress<string> log, CancellationToken ct)
    {
        var count = 0;
        foreach (var src in Directory.EnumerateFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(to, Path.GetRelativePath(from, src));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(src, dest, true);
            if (++count % 500 == 0) log.Report($"  {count} files copied…");
        }
        log.Report($"  {count} files copied.");
    }

    /// <summary>Updates another game's server to Steam's latest build (the game updates; saves and settings stay).</summary>
    public static async Task UpdateGameAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        if (s.IsMinecraft) throw new InvalidOperationException("Minecraft servers update from the Mods page.");
        if (!s.Game.CanUpdate) throw new InvalidOperationException("This server didn't come from Steam, so HostPilot can't update it. Replace its files on the Files page.");
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        if (s.Game.Download is { } download)
        {
            await download(s.Dir, log, ct);
            return;
        }
        log.Report($"Updating {s.Game.Name} with SteamCMD…");
        await SteamCmd.InstallAsync(s.Game.SteamAppId, s.Dir, log, ct);
        log.Report("Up to date.");
    }
}

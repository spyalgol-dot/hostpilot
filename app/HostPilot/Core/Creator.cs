namespace HostPilot.Core;

public sealed record CreateRequest(string Name, string McVersion, int RamMb, int Port, bool AllowCracked, bool AcceptEula, bool Optimize = true);

public sealed record GameCreateRequest(string Game, string Name, int Port, string? Password, int MaxPlayers);

/// <summary>Builds a ready-to-start Fabric server folder.</summary>
public static class Creator
{
    public static async Task<string> CreateFabricAsync(CreateRequest r, IProgress<string> log, CancellationToken ct = default)
    {
        if (!r.AcceptEula) throw new InvalidOperationException("Tick the box to accept the Minecraft EULA first.");
        if (string.IsNullOrWhiteSpace(r.Name)) throw new InvalidOperationException("Give the server a name.");
        if (r.RamMb < 1024) throw new InvalidOperationException("Give the server at least 1 GB of RAM.");

        var dir = Paths.NewServerDir(r.Name);
        try
        {
            var (loader, installer) = await Versions.FabricLatestAsync(ct);
            log.Report($"Downloading Minecraft {r.McVersion} server…");
            var (url, sha1) = await Versions.ServerJarAsync(r.McVersion, ct);
            await Http.DownloadAsync(url, Path.Combine(dir, "server.jar"), sha1, log, ct);

            log.Report($"Downloading Fabric loader {loader}…");
            await Http.DownloadAsync(Versions.FabricServerLauncherUrl(r.McVersion, loader, installer),
                Path.Combine(dir, "fabric-server-launch.jar"), null, log, ct);
            File.WriteAllText(Path.Combine(dir, "fabric-server-launcher.properties"), "serverJar=server.jar\n");
            var mods = Path.Combine(dir, "mods");
            Directory.CreateDirectory(mods);
            if (r.Optimize) await Optimizer.InstallAsync(r.McVersion, mods, log, ct);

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
            props.Save(Path.Combine(dir, "server.properties"));

            // The user ticked the EULA box in the panel; that is the acceptance written here.
            File.WriteAllText(Path.Combine(dir, "eula.txt"),
                "# Accepted in HostPilot: https://aka.ms/MinecraftEULA\neula=true\n");

            new ServerConfig
            {
                Name = r.Name.Trim(),
                McVersion = r.McVersion,
                Loader = "fabric",
                LoaderVersion = loader,
                RamMb = r.RamMb,
                // Launcher 1.1+ ignores serverJar= in the properties file and would download Minecraft a second
                // time on first start (and sit at "starting" on a slow link); this flag points it at our copy.
                LaunchArgs = ["-Dfabric.installer.server.gameJar=server.jar", "-jar", "fabric-server-launch.jar", "nogui"],
            }.Save(dir);
            log.Report("Server created.");
            return dir;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>Downloads another game's dedicated server with SteamCMD into a new server folder.</summary>
    public static async Task<string> CreateGameAsync(GameCreateRequest r, IProgress<string> log, CancellationToken ct = default)
    {
        if (!Games.Known(r.Game) || Games.Get(r.Game).Id == Games.Minecraft) throw new InvalidOperationException("Pick a game.");
        var game = Games.Get(r.Game);
        var name = r.Name?.Trim() ?? "";
        var password = string.IsNullOrEmpty(r.Password) ? null : r.Password;
        if (name.Length == 0) throw new InvalidOperationException("Give the server a name.");
        if (!Games.SafeText(name) || !Games.SafeText(password))
            throw new InvalidOperationException("Use up to 64 characters without quotes (\") in the name and password.");
        if (r.Port is < 1024 or > 65000) throw new InvalidOperationException("Pick a port between 1024 and 65000.");
        if (game.NeedsPassword && password == null) throw new InvalidOperationException($"{game.Name} needs a password.");
        var max = Math.Clamp(r.MaxPlayers, 1, 64);
        if (game.Check(new GameSetup("", name, r.Port, password, max, 0)) is { } problem) throw new InvalidOperationException(problem);

        var dir = Paths.NewServerDir(name);
        try
        {
            log.Report($"Downloading the {game.Name} dedicated server with SteamCMD. The first download can be a few GB.");
            await SteamCmd.InstallAsync(game.SteamAppId, dir, log, ct);
            if (!File.Exists(Path.Combine(dir, game.Exe)))
                throw new InvalidOperationException($"The download finished, but {game.Exe} isn't there. Try creating it again.");
            new ServerConfig
            {
                Name = name,
                Game = game.Id,
                GamePort = r.Port,
                GamePassword = password,
                MaxPlayers = max,
                ConsolePort = game.TelnetConsole ? Net.FreePort(8081) : 0,
                Loader = "",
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

    /// <summary>Updates another game's server to Steam's latest build (the game updates; saves and settings stay).</summary>
    public static async Task UpdateGameAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        if (s.IsMinecraft) throw new InvalidOperationException("Minecraft servers update from the Mods tab.");
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        log.Report($"Updating {s.Game.Name} with SteamCMD…");
        await SteamCmd.InstallAsync(s.Game.SteamAppId, s.Dir, log, ct);
        log.Report("Up to date.");
    }
}

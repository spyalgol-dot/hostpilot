namespace HostPilot.Core;

public sealed record CreateRequest(string Name, string McVersion, int RamMb, int Port, bool AllowCracked, bool AcceptEula, bool Optimize = true);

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
}

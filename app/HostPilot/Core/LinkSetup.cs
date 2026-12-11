using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Puts the HostPilot Link mod (shipped next to the app as link/hostpilot-link-*+&lt;mc&gt;.jar) into a Fabric
/// server before each start, makes sure Fabric API is there, and writes the mod's config.
/// </summary>
public static class LinkSetup
{
    /// <summary>The app's own panel port, set at startup; the mod connects back to it.</summary>
    public static int AppPort { get; set; } = 8765;

    public static string? JarFor(string mcVersion)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "link");
        return Directory.Exists(dir)
            ? Directory.GetFiles(dir, $"hostpilot-link-*+{mcVersion}.jar").OrderDescending().FirstOrDefault()
            : null;
    }

    public static bool Supported(ServerConfig c) => c.Loader == "fabric" && JarFor(c.McVersion) != null;

    public static async Task PrepareAsync(ServerInstance s, IProgress<string> log)
    {
        var jar = JarFor(s.Config.McVersion);
        if (s.Config.Loader != "fabric" || jar == null) return;
        var mods = Path.Combine(s.Dir, "mods");
        Directory.CreateDirectory(mods);

        if (!Directory.GetFiles(mods, "fabric-api*.jar").Any())
        {
            log.Report("Adding Fabric API (the Link mod needs it)…");
            await Modrinth.InstallLatestAsync("fabric-api", s.Config.McVersion, "fabric", mods);
        }

        foreach (var old in Directory.GetFiles(mods, "hostpilot-link-*.jar"))
            if (!string.Equals(Path.GetFileName(old), Path.GetFileName(jar), StringComparison.OrdinalIgnoreCase))
                File.Delete(old);
        File.Copy(jar, Path.Combine(mods, Path.GetFileName(jar)), true);

        if (string.IsNullOrEmpty(s.Config.LinkToken)) s.UpdateConfig(c => c.LinkToken = Files.RandomToken());
        if (Tailscale.Installed) await Tailscale.StatusAsync(fresh: true); // the join guard needs today's device list
        var config = Settings(s);
        config["url"] = $"ws://127.0.0.1:{AppPort}/link/{s.Id}?token={s.Config.LinkToken}";
        Directory.CreateDirectory(Path.Combine(s.Dir, "config"));
        Files.WriteAtomic(Path.Combine(s.Dir, "config", "hostpilot-link.json"), config.ToJsonString());
    }

    /// <summary>The live-updatable part of the mod's settings: owners and (with Tailscale) the join guard.</summary>
    public static JsonObject Settings(ServerInstance s)
    {
        var ts = Tailscale.Cached;
        var cracked = s.Props().Get("online-mode") == "false";
        var peers = new JsonObject();
        foreach (var (ip, p) in ts?.ByIp ?? []) peers[ip] = p.UserId;
        // The join guard and name locks go by Tailscale accounts, so they only apply when friends come in over Tailscale.
        var viaTailscale = s.Config.Connection == Connections.Tailscale;
        var locks = new JsonObject();
        if (s.Config.LockNames && viaTailscale)
            foreach (var (name, user) in s.Config.NameLocks) locks[name] = user;
        return new JsonObject
        {
            ["owners"] = new JsonArray(s.Config.Owners.Select(o => (JsonNode)o).ToArray()),
            ["tailscaleOnly"] = cracked && viaTailscale && s.Config.TailscaleOnly && ts?.Running == true,
            ["self"] = ts?.SelfUserId,
            ["peers"] = peers,
            ["nameLocks"] = locks,
            ["aliases"] = new JsonArray(s.Scripts.Aliases().Select(a => (JsonNode)a).ToArray()),
            ["hideOwnerCommands"] = s.Config.HideOwnerCommands,
            ["allowFastMovement"] = s.Config.AllowFastMovement,
        };
    }
}

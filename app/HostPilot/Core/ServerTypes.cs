using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>A kind of Minecraft server HostPilot can make.</summary>
/// <param name="AddonDir">Where its add-ons live: "mods", "plugins", or null when it takes none.</param>
/// <param name="ModrinthLoaders">Modrinth's names for add-ons that run on it, best match first.</param>
public sealed record ServerType(string Id, string Name, string About, string? AddonDir, string[] ModrinthLoaders)
{
    public bool HasPlugins => AddonDir == "plugins";
}

/// <summary>
/// The server types and where each one comes from: its version list, its newest build for a Minecraft version, and
/// how it's installed. Every download comes from the project's own site and is checked against its checksum when the
/// project publishes one. The parsing is kept apart from the downloading so tests need no internet.
/// </summary>
public static partial class ServerTypes
{
    const string PaperApi = "https://fill.papermc.io/v3/projects/paper";
    const string PurpurApi = "https://api.purpurmc.org/v2/purpur";
    const string NeoForgeMaven = "https://maven.neoforged.net";
    const string ForgePromotions = "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
    const string ForgeMaven = "https://maven.minecraftforge.net/net/minecraftforge/forge";

    public static readonly ServerType[] All =
    [
        new("fabric", "Fabric", "Mods, and everything HostPilot can do: live inventories, chat, scripts and the Bot.", "mods", ["fabric"]),
        new("paper", "Paper", "Fast, and runs plugins. Friends join with plain Minecraft.", "plugins", ["paper", "spigot", "bukkit"]),
        new("purpur", "Purpur", "Paper with many more gameplay settings. Runs the same plugins.", "plugins", ["purpur", "paper", "spigot", "bukkit"]),
        new("neoforge", "NeoForge", "Big modpacks and mods for newer Minecraft versions. Friends need the same mods.", "mods", ["neoforge"]),
        new("forge", "Forge", "Mods and modpacks for older Minecraft versions. Friends need the same mods.", "mods", ["forge"]),
        new("vanilla", "Vanilla", "Plain Minecraft from Mojang, with no mods or plugins.", null, []),
    ];

    /// <summary>The type of a server, or null for one HostPilot only knows from an import (Quilt, Spigot…).</summary>
    public static ServerType? Find(string? id) => All.FirstOrDefault(t => t.Id == id);

    public static ServerType Get(string? id) => Find(id) ?? throw new InvalidOperationException("Pick a server type.");

    /// <summary>Imported servers of a type HostPilot can't make itself still have a folder for their add-ons.</summary>
    public static string? AddonDir(ServerConfig c) => Find(c.Loader) is { } t ? t.AddonDir
        : c.Loader is "spigot" or "craftbukkit" or "bukkit" or "folia" ? "plugins" : "mods";

    public static string[] Loaders(ServerConfig c) => Find(c.Loader)?.ModrinthLoaders
        ?? (AddonDir(c) == "plugins" ? ["spigot", "bukkit"] : c.Loader == "quilt" ? ["quilt", "fabric"] : [c.Loader]);

    // ---------- Minecraft versions each type has ----------

    static readonly Dictionary<string, (List<string> list, DateTime at)> _versions = [];

    /// <summary>Release versions this type can run, newest first. Kept for an hour, like Mojang's list.</summary>
    public static async Task<List<string>> VersionsAsync(string type, CancellationToken ct = default)
    {
        var t = Get(type);
        if (t.Id == "fabric") return await Versions.FabricReleasesAsync(ct);
        lock (_versions)
            if (_versions.TryGetValue(t.Id, out var kept) && DateTime.UtcNow - kept.at < TimeSpan.FromHours(1)) return kept.list;
        var releases = await Versions.ReleasesAsync(ct);
        HashSet<string>? has = t.Id switch
        {
            "paper" => PaperVersions(await Http.GetJsonAsync<JsonNode>(PaperApi, ct)),
            "purpur" => PurpurVersions(await Http.GetJsonAsync<JsonNode>(PurpurApi, ct)),
            "neoforge" => (await NeoForgeListAsync(ct)).Select(NeoForgeMinecraft).OfType<string>().ToHashSet(),
            "forge" => ForgeVersions(await Http.GetJsonAsync<JsonNode>(ForgePromotions, ct)),
            _ => null, // vanilla: every release
        };
        var list = releases.Where(v => has?.Contains(v) != false && Safe(t.Id, v, releases)).ToList();
        if (list.Count == 0) throw new InvalidOperationException($"{t.Name}'s version list came back empty. Try again.");
        lock (_versions) _versions[t.Id] = (list, DateTime.UtcNow);
        return list;
    }

    /// <summary>
    /// Leaves out old versions that are open to the Log4j hole of December 2021 (CVE-2021-44228), where one chat message
    /// can take over the PC. From 1.17 on, a Java option HostPilot always sets closes it. Before that only the server
    /// itself can: Paper, Purpur and Forge fixed the last patch of each version (1.16.5, 1.12.2…), Mojang none.
    /// </summary>
    internal static bool Safe(string type, string mc, IEnumerable<string> releases)
    {
        if (Compare(mc, "1.17") >= 0) return true;
        var oldest = type switch { "paper" or "forge" => "1.12.2", "purpur" => "1.16.5", _ => "1.17" };
        var minor = string.Join('.', mc.Split('.').Take(2));
        return Compare(mc, oldest) >= 0 && !releases.Any(r => (r == minor || r.StartsWith(minor + ".")) && Compare(r, mc) > 0);
    }

    /// <summary>Paper groups its versions ({"1.21": ["1.21.11", …]}); only the versions matter here.</summary>
    internal static HashSet<string> PaperVersions(JsonNode? project) =>
        (project?["versions"] as JsonObject)?.SelectMany(g => g.Value as JsonArray ?? []).Select(v => (string?)v).OfType<string>().ToHashSet() ?? [];

    internal static HashSet<string> PurpurVersions(JsonNode? project) =>
        (project?["versions"] as JsonArray)?.Select(v => (string?)v).OfType<string>().ToHashSet() ?? [];

    internal static HashSet<string> ForgeVersions(JsonNode? promotions) =>
        (promotions?["promos"] as JsonObject)?.Select(p => p.Key[..Math.Max(0, p.Key.LastIndexOf('-'))])
            .Where(v => v.Length > 0).ToHashSet() ?? [];

    /// <summary>Numeric order of Minecraft versions: 1.9 &lt; 1.21.4 &lt; 26.1.</summary>
    internal static int Compare(string a, string b)
    {
        static int[] Parts(string v) => v.Split('.', '-').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var (x, y) = (Parts(a), Parts(b));
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
            if (x.ElementAtOrDefault(i).CompareTo(y.ElementAtOrDefault(i)) is var c and not 0) return c;
        return 0;
    }

    // ---------- the build to install ----------

    internal sealed record Build(string Version, string Url, string? Checksum);

    /// <summary>The newest build Paper calls stable, or null while a new Minecraft version only has test builds.</summary>
    internal static Build? PaperBuild(JsonArray? builds) => builds?.OfType<JsonObject>()
        .Where(b => string.Equals((string?)b["channel"], "STABLE", StringComparison.OrdinalIgnoreCase))
        .Select(b => (id: b["id"]?.ToString(), file: b["downloads"]?["server:default"]))
        .Where(b => b.id != null && (string?)b.file?["url"] != null)
        .OrderByDescending(b => long.TryParse(b.id, out var n) ? n : 0)
        .Select(b => new Build(b.id!, (string)b.file!["url"]!, (string?)b.file["checksums"]?["sha256"]))
        .FirstOrDefault();

    internal static Build? PurpurBuild(JsonNode? latest, string mc) => latest?["build"]?.ToString() is { Length: > 0 } id
        ? new Build(id, $"{PurpurApi}/{Uri.EscapeDataString(mc)}/{Uri.EscapeDataString(id)}/download", (string?)latest["md5"])
        : null;

    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?(-beta)?$")]
    private static partial Regex NeoForgeVersion();

    /// <summary>
    /// The Minecraft version in a NeoForge version: 21.1.77 is for 1.21.1, 21.0.5 for 1.21, and since Minecraft 26
    /// 26.4.1.5 is for 26.4.1 and 26.4.0.5 for 26.4. Null for joke and snapshot builds.
    /// </summary>
    internal static string? NeoForgeMinecraft(string version)
    {
        var m = NeoForgeVersion().Match(version);
        if (!m.Success) return null;
        var (a, b, c) = (int.Parse(m.Groups[1].Value), m.Groups[2].Value, m.Groups[3].Value);
        if (a >= 26) return !m.Groups[4].Success ? null : c == "0" ? $"{a}.{b}" : $"{a}.{b}.{c}";
        return a < 20 || m.Groups[4].Success ? null : b == "0" ? $"1.{a}" : $"1.{a}.{b}";
    }

    /// <summary>The newest NeoForge for a Minecraft version; a beta only when there's nothing else yet.</summary>
    internal static string? NeoForgeFor(IEnumerable<string> versions, string mc) => versions
        .Where(v => NeoForgeMinecraft(v) == mc)
        .OrderBy(v => v.EndsWith("-beta")).ThenByDescending(v => v, Comparer<string>.Create(Compare))
        .FirstOrDefault();

    /// <summary>The Forge build its site recommends, or the latest when none is recommended yet.</summary>
    internal static string? ForgeFor(JsonNode? promotions, string mc) =>
        (string?)promotions?["promos"]?[$"{mc}-recommended"] ?? (string?)promotions?["promos"]?[$"{mc}-latest"];

    static async Task<List<string>> NeoForgeListAsync(CancellationToken ct) =>
        ((await Http.GetJsonAsync<JsonNode>($"{NeoForgeMaven}/api/maven/versions/releases/net/neoforged/neoforge", ct))?["versions"] as JsonArray)?
            .Select(v => (string?)v).OfType<string>().ToList() ?? [];

    // ---------- installing ----------

    public sealed record Installed(string? Version, List<string> LaunchArgs);

    /// <summary>Puts the server program into dir. build picks an exact NeoForge or Forge build (modpacks name theirs).</summary>
    public static async Task<Installed> InstallAsync(string type, string mc, string? build, string dir, IProgress<string> log, CancellationToken ct = default)
    {
        var t = Get(type);
        // Both can come from a modpack, and both end up in web addresses.
        if (Exact(mc) == null) throw new InvalidOperationException("Pick a Minecraft version.");
        switch (t.Id)
        {
            case "fabric":
            {
                var (loader, installer) = await Versions.FabricLatestAsync(ct);
                await MojangJarAsync();
                log.Report($"Downloading Fabric loader {loader}…");
                await Http.DownloadAsync(Versions.FabricServerLauncherUrl(mc, loader, installer),
                    Path.Combine(dir, "fabric-server-launch.jar"), null, log, ct);
                File.WriteAllText(Path.Combine(dir, "fabric-server-launcher.properties"), "serverJar=server.jar\n");
                // Launcher 1.1+ ignores serverJar= in the properties file and would download Minecraft a second
                // time on first start (and sit at "starting" on a slow link); this flag points it at our copy.
                return new(loader, ["-Dfabric.installer.server.gameJar=server.jar", "-jar", "fabric-server-launch.jar", "nogui"]);
            }
            case "vanilla":
                await MojangJarAsync();
                return new(null, ["-jar", "server.jar", "nogui"]);
            case "paper":
                return await JarAsync(PaperBuild(await Http.GetJsonAsync<JsonArray>($"{PaperApi}/versions/{Uri.EscapeDataString(mc)}/builds", ct))
                    ?? throw new InvalidOperationException($"Paper has no stable build for Minecraft {mc} yet. Pick an older version, or another server type."));
            case "purpur":
                return await JarAsync(PurpurBuild(await Http.GetJsonAsync<JsonNode>($"{PurpurApi}/{Uri.EscapeDataString(mc)}/latest", ct), mc)
                    ?? throw new InvalidOperationException($"Purpur has no build for Minecraft {mc} yet. Pick an older version."));
            case "neoforge":
            {
                var v = Exact(build) ?? NeoForgeFor(await NeoForgeListAsync(ct), mc)
                    ?? throw new InvalidOperationException($"NeoForge has no build for Minecraft {mc}. Pick another version.");
                return await InstallerAsync(v, $"{NeoForgeMaven}/releases/net/neoforged/neoforge/{v}/neoforge-{v}-installer.jar");
            }
            default:
            {
                var newest = ForgeFor(await Http.GetJsonAsync<JsonNode>(ForgePromotions, ct), mc);
                // Packs for old versions often name a build from before the Log4j fix (see Safe). Forge's newer builds
                // for the same old Minecraft version run the same mods.
                if (Compare(mc, "1.18.1") < 0 && newest != null && Exact(build) is { } asked && Compare(asked, newest) < 0) build = null;
                var v = Exact(build) ?? newest
                    ?? throw new InvalidOperationException($"Forge has no build for Minecraft {mc}. Pick another version.");
                return await InstallerAsync(v, $"{ForgeMaven}/{mc}-{v}/forge-{mc}-{v}-installer.jar");
            }
        }

        async Task MojangJarAsync()
        {
            log.Report($"Downloading Minecraft {mc} server…");
            var (url, sha1) = await Versions.ServerJarAsync(mc, ct);
            await Http.DownloadAsync(url, Path.Combine(dir, "server.jar"), sha1, log, ct);
        }

        async Task<Installed> JarAsync(Build b)
        {
            log.Report($"Downloading {t.Name} {mc}, build {b.Version}…");
            await Http.DownloadAsync(b.Url, Path.Combine(dir, "server.jar"), b.Checksum, log, ct);
            return new(b.Version, ["-jar", "server.jar", "nogui"]);
        }

        // NeoForge and Forge build their server on this PC: their installer downloads Mojang's jar and patches it.
        async Task<Installed> InstallerAsync(string version, string url)
        {
            log.Report($"Downloading the {t.Name} {version} installer…");
            var jar = Path.Combine(dir, "hostpilot-installer.jar");
            await Http.DownloadAsync(url, jar, await PublishedSha1Async(url, ct), log, ct);
            var java = await Java.ResolveAsync(await Versions.JavaMajorAsync(mc, ct), log, ct);
            log.Report($"Installing {t.Name}. This takes a few minutes the first time…");
            await RunInstallerAsync(java, dir, Path.GetFileName(jar), t.Name, log, ct);
            foreach (var left in new[] { jar, jar + ".log", Path.Combine(dir, "installer.log") }) File.Delete(left);
            return new(version, InstallerLaunchArgs(dir)
                ?? throw new InvalidOperationException($"The {t.Name} installer finished but left no server to start. Try again, or pick another version."));
        }
    }

    /// <summary>A version a modpack asks for goes into a web address, so only plain version text is taken.</summary>
    internal static string? Exact(string? build) => string.IsNullOrWhiteSpace(build) ? null
        : Regex.IsMatch(build, @"^[A-Za-z0-9][A-Za-z0-9.+_-]{0,60}$") ? build
        : throw new InvalidOperationException("HostPilot can't read that version number.");

    /// <summary>Maven sites keep a .sha1 file beside each download; null when this one doesn't.</summary>
    static async Task<string?> PublishedSha1Async(string url, CancellationToken ct)
    {
        using var res = await Http.Client.GetAsync(url + ".sha1", ct);
        if (!res.IsSuccessStatusCode) return null;
        var text = (await res.Content.ReadAsStringAsync(ct)).Trim();
        return Regex.IsMatch(text, "^[0-9a-fA-F]{40}$") ? text : null;
    }

    static async Task RunInstallerAsync(string java, string dir, string jar, string name, IProgress<string> log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(java)
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in new[] { "-Djava.awt.headless=true", "-jar", jar, "--installServer" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Java did not start.");
        var last = new Queue<string>();
        var shown = Stopwatch.StartNew();
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            lock (last)
            {
                last.Enqueue(l.Trim());
                while (last.Count > 6) last.Dequeue();
                // The installer writes thousands of lines; one every few seconds shows it's alive.
                if (shown.Elapsed < TimeSpan.FromSeconds(3)) return;
                shown.Restart();
            }
            log.Report("  " + (l.Length > 140 ? l.Trim()[..Math.Min(140, l.Trim().Length)] + "…" : l.Trim()));
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(30));
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); await p.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { /* it just ended */ }
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"The {name} installer took longer than 30 minutes and was stopped. Check your internet connection and try again.");
        }
        if (p.ExitCode == 0) return;
        lock (last) throw new InvalidOperationException($"The {name} installer failed: {string.Join(" / ", last)}");
    }

    /// <summary>
    /// How to start what a NeoForge or Forge installer left behind. Since Minecraft 1.17 that's an argument file in
    /// libraries (the same one its run.bat or run.sh uses; HostPilot sets the memory itself); before that, a forge jar.
    /// </summary>
    internal static List<string>? InstallerLaunchArgs(string dir)
    {
        var libraries = Path.Combine(dir, "libraries");
        if (Directory.Exists(libraries) &&
            Directory.EnumerateFiles(libraries, OperatingSystem.IsWindows() ? "win_args.txt" : "unix_args.txt", SearchOption.AllDirectories).Order(StringComparer.Ordinal).LastOrDefault() is { } args)
            return ["@" + Path.GetRelativePath(dir, args).Replace('\\', '/'), "nogui"];
        var jar = Directory.GetFiles(dir, "forge-*.jar").Select(f => Path.GetFileName(f))
            .FirstOrDefault(f => !f.Contains("installer", StringComparison.OrdinalIgnoreCase));
        return jar == null ? null : ["-jar", jar, "nogui"];
    }

    // ---------- modpacks ----------

    /// <summary>The server a modpack needs, from the "dependencies" in its index.</summary>
    internal static (string type, string? build) ForPack(JsonObject dependencies)
    {
        // Fabric's loader is backwards compatible, so packs get the newest one. NeoForge and Forge packs are tested
        // with one build, and a newer one can break them.
        if (dependencies["fabric-loader"] != null) return ("fabric", null);
        foreach (var type in new[] { "neoforge", "forge" })
            if ((string?)dependencies[type] is { } build) return (type, build);
        throw new InvalidOperationException("HostPilot installs Fabric, NeoForge and Forge modpacks. This one uses " +
            string.Join(", ", dependencies.Select(d => d.Key).Where(k => k != "minecraft")) + ".");
    }
}

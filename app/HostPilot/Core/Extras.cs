using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Things a Minecraft server can offer friends beside the game itself, each on a port of its own: phones, tablets and
/// consoles (Geyser and Floodgate), voice chat (Simple Voice Chat) and a live map in the browser (BlueMap). HostPilot
/// installs the add-ons, picks the ports and keeps their settings in step with how friends connect.
/// </summary>
public static partial class Extras
{
    public const string Bedrock = "bedrock", Voice = "voice", Map = "map";

    /// <param name="Slugs">Modrinth names, installed in this order.</param>
    /// <param name="Ids">What the jars call themselves, as a mod or as a plugin.</param>
    /// <param name="Needs">Something the host has to agree to first, or null.</param>
    public sealed record Extra(string Id, string Name, string About, int DefaultPort, string[] Protos, string What, string[] Slugs, string[] Ids, string[] Loaders, string? Needs = null);

    public static readonly Extra[] All =
    [
        // Newer Bedrock versions ask for the server over TCP and then play over UDP, on the same port number.
        new(Bedrock, "Phones, tablets and consoles", "Friends on Bedrock Edition play on this server too. Free, and they don't need a Java account.",
            19132, ["udp", "tcp"], "phones and consoles", ["geyser", "floodgate"], ["geyser", "floodgate"], ["fabric", "neoforge", "paper", "purpur"]),
        new(Voice, "Voice chat", "Hear players who are near you in the game. Friends who want to talk add the same mod; the others can still join.",
            24454, ["udp"], "voice chat", ["simple-voice-chat"], ["voicechat"], ["fabric", "neoforge", "forge", "paper", "purpur"]),
        new(Map, "Live map", "Your world in 3D in the browser, with everyone on it. Friends on your network can open it, never the whole internet.",
            8100, ["tcp"], "live map", ["bluemap"], ["bluemap"], ["fabric", "neoforge", "forge", "paper", "purpur"],
            "I own Minecraft: Java Edition and accept its licence, and the map may download the game's files from Mojang to draw the blocks."),
    ];

    public static Extra Get(string? id) => All.FirstOrDefault(e => e.Id == id) ?? throw new InvalidOperationException("Pick one of the extras.");

    public static bool Fits(ServerConfig c, Extra e) => e.Loaders.Contains(c.Loader);

    public static int? PortOf(ServerInstance s, string id) => s.IsMinecraft && s.Config.ExtraPorts.TryGetValue(id, out var p) ? p : null;

    /// <summary>The ports the router may forward: everything but the map, which shows where everyone is.</summary>
    public static IEnumerable<(int port, string proto, string what)> ForFriends(ServerConfig c) =>
        Every(c).Where(p => p.what != Get(Map).What);

    /// <summary>Every port the extras use on this PC.</summary>
    public static IEnumerable<(int port, string proto, string what)> Every(ServerConfig c) =>
        All.Where(e => c.ExtraPorts.ContainsKey(e.Id)).SelectMany(e => e.Protos.Select(proto => (c.ExtraPorts[e.Id], proto, e.What)));

    internal static bool Is(Mods.Installed m, string id) =>
        m.Id?.StartsWith(id, StringComparison.OrdinalIgnoreCase) == true || m.Name.StartsWith(id, StringComparison.OrdinalIgnoreCase);

    static List<Mods.Installed> Jars(ServerInstance s, Extra e, List<Mods.Installed> mods) =>
        mods.Where(m => e.Ids.Any(id => Is(m, id))).ToList();

    /// <summary>Ports that are free on this PC and that no other server is meant to use.</summary>
    internal static int FreePort(Extra e, IReadOnlySet<int> taken)
    {
        for (var p = e.DefaultPort; p < e.DefaultPort + 200; p++)
            if (!taken.Contains(p) && e.Protos.All(proto => proto == "udp" ? Net.UdpPortFree(p) : Net.PortFree(p))) return p;
        throw new InvalidOperationException($"No free port for {e.Name.ToLowerInvariant()}.");
    }

    /// <summary>Installs an extra and gives it a port. The server has to be off; it works from the next start.</summary>
    public static async Task AddAsync(ServerInstance s, string id, IReadOnlySet<int> taken, IProgress<string> log, CancellationToken ct = default)
    {
        var e = Get(id);
        if (!s.IsMinecraft || !Fits(s.Config, e))
            throw new InvalidOperationException($"{e.Name} works on {string.Join(", ", e.Loaders.Select(l => ServerTypes.Get(l).Name))} servers. This one is {ServerTypes.Find(s.Config.Loader)?.Name ?? s.Config.Loader}.");
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        var had = Mods.List(s);
        foreach (var off in Jars(s, e, had).Where(m => !m.Enabled)) Mods.SetEnabled(s, off.File, true);
        try
        {
            for (var i = 0; i < e.Slugs.Length; i++)
                if (!had.Any(m => Is(m, e.Ids[i]))) await InstallAsync(s, e.Slugs[i], log, ct);
        }
        catch
        {
            // Half of it is worse than none: Geyser without Floodgate would ask phone players for a Java account.
            foreach (var m in Jars(s, e, Mods.List(s)).Where(m => had.All(h => h.File != m.File)))
                try { File.Delete(Path.Combine(Mods.ModsDir(s), m.File)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { /* the real reason matters more */ }
            throw;
        }
        var port = FreePort(e, taken);
        s.UpdateConfig(c => c.ExtraPorts = new(c.ExtraPorts) { [e.Id] = port });
        WriteSettings(s);
        if (s.Config.RouterPortsOpen && e.Id != Map)
        {
            try { await Upnp.OpenAsync(e.Protos.Select(p => (port, p)), $"HostPilot {s.Config.Name}"); }
            catch (Exception x) when (x is InvalidOperationException or HttpRequestException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                log.Report($"The router didn't open port {port}: {x.Message} Close and open the ports again on the Friends page.");
            }
        }
        log.Report($"{e.Name}: ready, on port {port}. It's on from the next start.");
    }

    /// <summary>Takes an extra off again. Its settings and the drawn map stay in the server's folder, in case it comes back.</summary>
    public static async Task RemoveAsync(ServerInstance s, string id, IProgress<string> log)
    {
        var e = Get(id);
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        if (s.Config.RouterPortsOpen && PortOf(s, id) is { } port && e.Id != Map)
        {
            try { await Upnp.CloseAsync(e.Protos.Select(p => (port, p))); }
            catch (Exception x) when (x is InvalidOperationException or HttpRequestException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                log.Report($"The router may still have port {port} open: {x.Message}");
            }
        }
        foreach (var m in Jars(s, e, Mods.List(s))) Mods.Retire(s, m.File);
        s.UpdateConfig(c =>
        {
            c.ExtraPorts = c.ExtraPorts.Where(p => p.Key != e.Id).ToDictionary();
            c.ExtraAddresses = c.ExtraAddresses.Where(p => p.Key != e.Id).ToDictionary();
        });
        log.Report($"{e.Name}: taken off.");
    }

    // ---------- downloads ----------

    static async Task InstallAsync(ServerInstance s, string slug, IProgress<string> log, CancellationToken ct)
    {
        // Modrinth has Floodgate for mod servers only; for Paper it comes from its makers.
        if (slug == "floodgate" && ServerTypes.AddonDir(s.Config) == "plugins") await FloodgatePluginAsync(s, log, ct);
        else await Mods.InstallAsync(s, slug, log, ct);
    }

    internal const string FloodgateBuild = "https://download.geysermc.org/v2/projects/floodgate/versions/latest/builds/latest";

    /// <summary>The file and its fingerprint, from what GeyserMC says about its newest build. Null when that isn't there: nothing unchecked is installed.</summary>
    internal static (string url, string sha256)? FloodgateFile(JsonNode? build) =>
        (string?)build?["downloads"]?["spigot"]?["sha256"] is { } sha && Regex.IsMatch(sha, "^[0-9a-fA-F]{64}$") ? ($"{FloodgateBuild}/downloads/spigot", sha.ToLowerInvariant()) : null;

    static async Task FloodgatePluginAsync(ServerInstance s, IProgress<string> log, CancellationToken ct)
    {
        var (url, sha) = FloodgateFile(await Http.GetJsonAsync<JsonNode>(FloodgateBuild, ct))
            ?? throw new InvalidOperationException("Floodgate's download page answered something HostPilot doesn't know. Try again later.");
        Directory.CreateDirectory(Mods.ModsDir(s));
        await Http.DownloadAsync(url, Path.Combine(Mods.ModsDir(s), "floodgate-spigot.jar"), sha, ct: ct);
        log.Report("Installed floodgate-spigot.jar.");
    }

    // ---------- settings ----------

    static string Folder(ServerInstance s, string plugin, string mod) =>
        ServerTypes.AddonDir(s.Config) == "plugins" ? Path.Combine(s.Dir, "plugins", plugin) : Path.Combine(s.Dir, "config", mod);

    /// <summary>
    /// Puts the ports into each add-on's own settings. Before every start, so that a hand-made change or a moved port
    /// can't leave the panel telling friends something that isn't true.
    /// </summary>
    public static void WriteSettings(ServerInstance s)
    {
        if (PortOf(s, Voice) is { } voice)
        {
            var path = Path.Combine(Folder(s, "voicechat", "voicechat"), "voicechat-server.properties");
            var props = PropertiesFile.Load(path);
            props.Set("port", voice.ToString());
            // In a lobby the server itself listens on this PC only, and voice would do the same.
            if (s.Config.Lobby != null) props.Set("bind_address", "*");
            else if (props.Get("bind_address") == "*") props.Set("bind_address", "");
            // A tunnel has an address of its own for voice. Every other way, the game finds it beside the server.
            props.Set("voice_host", s.Config.Connection == Connections.Playit ? s.Config.ExtraAddresses.GetValueOrDefault(Voice) ?? "" : "");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            props.Save(path);
        }
        if (PortOf(s, Map) is { } map)
        {
            var dir = Folder(s, "BlueMap", "bluemap");
            SetLine(Path.Combine(dir, "core.conf"), "accept-download", "true"); // the host ticked it in the panel
            SetLine(Path.Combine(dir, "webserver.conf"), "port", map.ToString());
        }
        if (PortOf(s, Bedrock) != null)
        {
            // Geyser's ports are given at the start (JavaArgs). Its own file only decides who checks the players: Xbox, through Floodgate.
            var dir = ServerTypes.AddonDir(s.Config) == "plugins" ? Path.Combine(s.Dir, "plugins") : Path.Combine(s.Dir, "config");
            foreach (var file in new[] { "Geyser-Spigot", "Geyser-Fabric", "Geyser-NeoForge" }.Select(d => Path.Combine(dir, d, "config.yml")).Where(File.Exists))
            {
                var text = File.ReadAllText(file);
                var next = AuthType().Replace(text, "$1floodgate$2");
                if (next != text) Files.WriteAtomic(file, next);
            }
        }
    }

    [GeneratedRegex(@"^(\s*auth-type:[ \t]*)(?:online|offline)([ \t]*(?:#.*)?\r?)$", RegexOptions.Multiline)]
    private static partial Regex AuthType();

    /// <summary>Sets one "key: value" line of a settings file, and leaves the rest as it is.</summary>
    internal static void SetLine(string path, string key, string value)
    {
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        var line = new Regex($@"^([ \t]*{Regex.Escape(key)}[ \t]*[:=][ \t]*)[^\r\n#]*", RegexOptions.Multiline);
        var next = line.IsMatch(text) ? line.Replace(text, m => m.Groups[1].Value + value, 1)
            : text + (text.Length > 0 && !text.EndsWith('\n') ? "\n" : "") + $"{key}: {value}\n";
        if (next == text) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Files.WriteAtomic(path, next);
    }

    /// <summary>
    /// What Java is told for phones: the port, and the way of connecting that Bedrock has used since 26.60 (NetherNet).
    /// Behind a router, players also have to be told this PC's addresses.
    /// </summary>
    public static List<string> JavaArgs(ServerInstance s) => JavaArgs(s, () => Connections.FriendAddresses());

    internal static List<string> JavaArgs(ServerInstance s, Func<IEnumerable<IPAddress>> here)
    {
        if (PortOf(s, Bedrock) is not { } port) return [];
        List<string> args = [$"-DgeyserUdpPort={port}", "-DgeyserTransport=nethernet"];
        if (s.Config is { Connection: Connections.Router, RouterPortsOpen: true, PublicAddress: { } wan } && IPAddress.TryParse(wan, out _))
            args.Add($"-DgeyserAdvertiseAddresses={string.Join(',', here().Select(i => i.ToString()).Prepend(wan))}");
        return args;
    }

    /// <summary>Before a start: forgets extras whose add-on is gone, writes the settings, and says when a port is taken.</summary>
    public static void Prepare(ServerInstance s, IProgress<string> log)
    {
        if (!s.IsMinecraft || s.Config.ExtraPorts.Count == 0) return;
        var mods = Mods.List(s);
        var gone = All.Where(e => s.Config.ExtraPorts.ContainsKey(e.Id) && !Jars(s, e, mods).Any(m => m.Enabled)).Select(e => e.Id).ToList();
        if (gone.Count > 0) s.UpdateConfig(c => c.ExtraPorts = c.ExtraPorts.Where(p => !gone.Contains(p.Key)).ToDictionary());
        WriteSettings(s);
        foreach (var (port, proto, what) in Every(s.Config))
            if (!(proto == "udp" ? Net.UdpPortFree(port) : Net.PortFree(port)))
                log.Report($"Port {port} is used by another program, so {what} won't work this time.{(port == 19132 ? " Minecraft for Windows (Bedrock) uses it while it's open." : "")}");
    }

    // ---------- what the panel shows ----------

    /// <param name="Address">What friends use: a host name for phones, a web address for the map.</param>
    /// <param name="Local">What works at home: this PC's address on the home network for phones, a web address on this PC for the map.</param>
    /// <param name="Problem">Why it doesn't reach friends the way they connect now, or null.</param>
    public sealed record Status(string Id, string Name, string About, bool Fits, bool On, int Port, string? Address, string? Local, string? Problem, string? Needs, string? Pasted);

    public static async Task<List<Status>> StatusAsync(ServerInstance s) => StatusOf(s, await Connections.AddressAsync(s), HomeAddress());

    /// <summary>This PC's address on the home network, or null.</summary>
    internal static string? HomeAddress() => Connections.FriendNetworks().FirstOrDefault(n => !n.Vpn)?.Ip.ToString();

    internal static List<Status> StatusOf(ServerInstance s, string? address, string? home)
    {
        if (!s.IsMinecraft) return [];
        var host = address == null ? null : Host(address);
        var way = s.Config.Connection;
        return All.Select(e =>
        {
            var port = PortOf(s, e.Id) ?? 0;
            var pasted = s.Config.ExtraAddresses.GetValueOrDefault(e.Id);
            if (port == 0) return new Status(e.Id, e.Name, e.About, Fits(s.Config, e), false, 0, null, null, null, e.Needs, null);
            var (to, problem) = e.Id switch
            {
                Bedrock when way == Connections.Playit => (null, "A playit tunnel for Bedrock carries only half of what newer phones need. Pick Tailscale or your router's ports, or play on the same Wi-Fi."),
                Voice when way == Connections.Playit && string.IsNullOrEmpty(pasted) => (null, "Voice needs a tunnel of its own. In playit, add one of type Simple Voice Chat and paste its address here."),
                Voice => ((string?)null, (string?)null), // the mod finds it by itself
                Map when Connections.IsPublic(way) => (null, "Only you and people on your home network can open the map: on the internet it would show everyone where your friends are."),
                Map => (host == null ? null : $"http://{host}:{port}", null),
                _ => (host, null),
            };
            return new Status(e.Id, e.Name, e.About, Fits(s.Config, e), true, port, to, e.Id switch { Map => $"http://localhost:{port}", Bedrock => home, _ => null }, problem, e.Needs, pasted);
        }).ToList();
    }

    /// <summary>An address without its port.</summary>
    internal static string Host(string address) => address.LastIndexOf(':') is > 0 and var i && address[(i + 1)..].All(char.IsAsciiDigit) ? address[..i] : address;
}

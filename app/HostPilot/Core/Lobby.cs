using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// One address for several Minecraft servers. The lobby is a small server of its own (Velocity, by the makers of Paper)
/// that friends join; it checks their Minecraft account and passes them on, and /server takes them to another one.
///
/// A server in a lobby can only be reached through it: it listens on this PC alone and turns away everyone who doesn't
/// come with the lobby's secret. That's what makes it safe that the server itself no longer checks accounts.
/// </summary>
public static partial class Lobby
{
    const string Api = "https://fill.papermc.io/v3/projects/velocity";
    const string SecretFile = "forwarding.secret", Settings = "velocity.toml", Jar = "velocity.jar";

    // ---------- the lobby itself ----------

    internal static GameDef Def(GameDef plain, ServerConfig c) => plain with
    {
        Exe = c.JavaPath ?? "java",
        Args = _ => ["-Xms128M", $"-Xmx{Math.Clamp(c.RamMb, 256, 2048)}M", "-XX:+UseG1GC", "-jar", Jar],
    };

    /// <summary>The newest build of the newest version that has a stable one; while a new version has only test builds, the one before.</summary>
    internal static async Task<(ServerTypes.Build build, int java)> NewestAsync(CancellationToken ct = default)
    {
        var versions = ServerTypes.PaperVersions(await Http.GetJsonAsync<JsonNode>(Api, ct))
            .OrderByDescending(v => v, Comparer<string>.Create(ServerTypes.Compare)).Take(4).ToList();
        foreach (var v in versions)
            if (ServerTypes.PaperBuild(await Http.GetJsonAsync<JsonArray>($"{Api}/versions/{Uri.EscapeDataString(v)}/builds", ct)) is { } build)
            {
                var about = await Http.GetJsonAsync<JsonNode>($"{Api}/versions/{Uri.EscapeDataString(v)}", ct);
                return (build, Math.Max(21, NeedsJava(about)));
            }
        throw new InvalidOperationException("The lobby's download has no finished version right now. Try again later.");
    }

    internal static int NeedsJava(JsonNode? version) =>
        version?["version"]?["java"]?["version"]?["minimum"] is JsonValue v && int.TryParse(v.ToString(), out var n) ? n : 0;

    /// <summary>Downloads the lobby's program into its folder and makes its secret.</summary>
    public static async Task<string> InstallAsync(string dir, IProgress<string> log, CancellationToken ct = default)
    {
        var (build, java) = await NewestAsync(ct);
        log.Report($"Downloading the lobby, build {build.Version}…");
        await DownloadAsync(dir, build, log, ct);
        await Java.ResolveAsync(java, log, ct);
        if (!File.Exists(Path.Combine(dir, SecretFile))) File.WriteAllText(Path.Combine(dir, SecretFile), Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant());
        return build.Version;
    }

    static async Task DownloadAsync(string dir, ServerTypes.Build build, IProgress<string> log, CancellationToken ct)
    {
        var fresh = Path.Combine(dir, Jar + ".new");
        await Http.DownloadAsync(build.Url, fresh, build.Checksum, log, ct);
        Files.MoveOver(fresh, Path.Combine(dir, Jar));
    }

    /// <summary>
    /// Before every start: the newest program (players on a new Minecraft version can't join an old one), the right Java,
    /// and the list of servers. Without internet it starts with what's there.
    /// </summary>
    internal static async Task PrepareAsync(ServerInstance s, IProgress<string> log)
    {
        var there = File.Exists(Path.Combine(s.Dir, Jar));
        try
        {
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(there ? 90 : 600));
            var (build, java) = await NewestAsync(soon.Token);
            if (!there || build.Version != s.Config.LoaderVersion)
            {
                log.Report($"Getting the lobby's newest build, {build.Version}…");
                await DownloadAsync(s.Dir, build, log, soon.Token);
                s.UpdateConfig(c => c.LoaderVersion = build.Version);
            }
            var path = await Java.ResolveAsync(java, log, soon.Token);
            if (path != s.Config.JavaPath) s.UpdateConfig(c => c.JavaPath = path);
        }
        catch (Exception e) when (there && File.Exists(s.Config.JavaPath) && e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or JsonException)
        {
            log.Report($"Couldn't look for a newer lobby ({e.Message}), so it starts with the one that's here.");
        }
        Secret(s);
        Files.WriteAtomic(Path.Combine(s.Dir, Settings), Toml(s));
    }

    /// <summary>What the lobby and its servers know and nobody else does.</summary>
    static string Secret(ServerInstance lobby)
    {
        var file = Path.Combine(lobby.Dir, SecretFile);
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: >= 16 } there && there.All(char.IsAsciiLetterOrDigit)) return there;
        var made = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();
        Files.WriteAtomic(file, made);
        return made;
    }

    /// <summary>The servers behind this lobby, in the host's order: friends arrive on the first one that's on.</summary>
    public static List<ServerInstance> Servers(ServerInstance lobby) =>
        lobby.Config.LobbyServers.Select(id => lobby.Sibling(id)).OfType<ServerInstance>().Where(m => m.Config.Lobby == lobby.Id).ToList();

    /// <summary>What players type after /server: plain letters, digits and dashes, each one once.</summary>
    internal static List<string> Commands(IEnumerable<string> names)
    {
        var list = new List<string>();
        foreach (var name in names)
        {
            var plain = NotPlain().Replace(name.Normalize(NormalizationForm.FormD).ToLowerInvariant(), "-").Trim('-');
            plain = Marks().Replace(plain, "");
            if (plain.Length > 24) plain = plain[..24].Trim('-');
            if (plain.Length == 0) plain = "server";
            if (plain == "try") plain = "try-server"; // the settings file has a line of that name
            var free = plain;
            for (var i = 2; list.Contains(free); i++) free = $"{plain}-{i}";
            list.Add(free);
        }
        return list;
    }

    [GeneratedRegex(@"[^a-z0-9\p{Mn}]+")] private static partial Regex NotPlain();
    [GeneratedRegex(@"\p{Mn}+")] private static partial Regex Marks();

    internal static string Toml(ServerInstance s)
    {
        var servers = Servers(s);
        return Toml(s.Config.Name, s.Port, s.Config.MaxPlayers, servers.Any(m => m.Config.Loader is "forge" or "neoforge"),
            [.. Commands(servers.Select(m => m.Config.Name)).Zip(servers, (command, m) => (command, m.Port))]);
    }

    internal static string Toml(string name, int port, int max, bool modded, List<(string command, int port)> servers)
    {
        // The name is read as text with <tags> in it.
        string Q(string v) => JsonSerializer.Serialize(v.Replace("<", "").Replace("\\", ""));
        var t = new StringBuilder();
        t.Append($$"""
            # HostPilot writes this file before every start.
            config-version = "2.7"
            bind = "0.0.0.0:{{port}}"
            motd = {{Q(name)}}
            show-max-players = {{max}}
            online-mode = true
            force-key-authentication = true
            prevent-client-proxy-connections = false
            player-info-forwarding-mode = "modern"
            forwarding-secret-file = "{{SecretFile}}"
            announce-forge = {{(modded ? "true" : "false")}}
            kick-existing-players = false
            ping-passthrough = "{{(modded ? "mods" : "disabled")}}"
            enable-player-address-logging = true

            [servers]

            """.ReplaceLineEndings("\n"));
        foreach (var (command, p) in servers) t.Append($"{command} = \"127.0.0.1:{p}\"\n");
        t.Append($"try = [{string.Join(", ", servers.Select(x => $"\"{x.command}\""))}]\n\n[forced-hosts]\n\n[advanced]\n\n[query]\nenabled = false\nport = {port}\n");
        return t.ToString();
    }

    // ---------- the servers in it ----------

    sealed record Way(string Slug, string[] Ids);

    /// <summary>The mod that lets a server take players from a lobby. Paper and Purpur have it built in.</summary>
    static Way? Mod(string loader) => loader switch
    {
        "fabric" => new("fabricproxy-lite", ["fabricproxy"]),
        "neoforge" or "forge" => new("proxy-compatible-forge", ["proxy-compatible", "proxy_compatible", "proxycompatible", "proxy compatible", "pcf"]),
        _ => null,
    };

    static List<Mods.Installed> ModJars(ServerInstance s) =>
        Mod(s.Config.Loader) is { } way ? Mods.List(s).Where(m => way.Ids.Any(id => Extras.Is(m, id))).ToList() : [];

    /// <summary>Why this server can't be in a lobby, in words, or null.</summary>
    public static string? Unfit(ServerInstance s, string? lobby = null)
    {
        if (!s.IsMinecraft) return "Only Minecraft servers can be in a lobby.";
        if (s.Config.Lobby is { } other && other != lobby && s.Sibling(other) is { } x && x.Config.LobbyServers.Contains(s.Id)) return $"It's already in {x.Config.Name}.";
        if (s.Cracked) return "TLauncher players are allowed on it, and a lobby checks everyone's Minecraft account.";
        if (Extras.PortOf(s, Extras.Bedrock) != null) return "Phones and consoles join it, and they can't come in through a lobby yet.";
        return Unfit(s.Config.Loader, s.Config.McVersion);
    }

    internal static string? Unfit(string loader, string mc)
    {
        bool From(string v) => mc.Length > 0 && ServerTypes.Compare(mc, v) >= 0;
        return loader switch
        {
            "paper" or "purpur" => From("1.13") ? null : "It needs Minecraft 1.13 or newer.",
            "fabric" => From("1.16") ? null : "It needs Minecraft 1.16 or newer.",
            "neoforge" or "forge" => From("1.20.2") ? null : "With Forge it needs Minecraft 1.20.2 or newer.",
            _ => "Minecraft's own plain server can't take players from a lobby. A Paper or Fabric server can.",
        };
    }

    /// <summary>Puts these servers in the lobby, in this order, and takes the others out.</summary>
    public static async Task SetAsync(ServerInstance lobby, List<string> ids, IProgress<string> log, CancellationToken ct = default)
    {
        ids = ids.Distinct().ToList();
        if (ids.Count > 30) throw new InvalidOperationException("Up to 30 servers in one lobby.");
        var now = Servers(lobby);
        var wanted = ids.Select(id => lobby.Sibling(id) ?? throw new InvalidOperationException("One of the servers is gone. Open the page again.")).ToList();
        var (come, go) = (wanted.Where(w => !now.Contains(w)).ToList(), now.Where(n => !wanted.Contains(n)).ToList());
        // Everything that could stop it halfway is asked first.
        foreach (var s in come)
            if (Unfit(s, lobby.Id) is { } why) throw new InvalidOperationException($"{s.Config.Name}: {why}");
        foreach (var s in come.Concat(go))
            if (s.IsRunning) throw new InvalidOperationException($"Stop {s.Config.Name} first. Going in or out of a lobby changes how friends reach it.");
        try
        {
            foreach (var s in go)
            {
                Leave(s);
                lobby.UpdateConfig(c => c.LobbyServers = c.LobbyServers.Where(x => x != s.Id).ToList());
                log.Report($"{s.Config.Name} is on its own again. Friends join it at port {s.Port}.");
            }
            foreach (var s in come)
            {
                using (s.Exclusive("joining a lobby"))
                {
                    await AddModAsync(s, log, ct);
                    var was = s.Props().Get("server-ip");
                    lobby.UpdateConfig(c => c.LobbyServers = [.. c.LobbyServers, s.Id]);
                    s.UpdateConfig(c => (c.Lobby, c.LobbyWasIp) = (lobby.Id, was));
                    Write(s, lobby);
                }
                s.Push();
                log.Report($"{s.Config.Name} is in the lobby.");
            }
            lobby.UpdateConfig(c => c.LobbyServers = wanted.Select(w => w.Id).ToList());
        }
        finally { lobby.Push(); }
    }

    static async Task AddModAsync(ServerInstance s, IProgress<string> log, CancellationToken ct)
    {
        if (Mod(s.Config.Loader) is not { } way) return;
        var jars = ModJars(s);
        if (jars.Any(j => j.Enabled)) return;
        if (jars.Count > 0) Mods.SetEnabled(s, jars[0].File, true);
        else await Mods.InstallAsync(s, way.Slug, log, ct);
    }

    static void Write(ServerInstance s, ServerInstance lobby)
    {
        var props = s.Props();
        props.Set("online-mode", "false"); // the lobby has checked them
        props.Set("server-ip", "127.0.0.1");
        props.Save(Path.Combine(s.Dir, "server.properties"));
        Forwarding(s, Secret(lobby));
    }

    /// <summary>Tells the server to take players from the lobby with this secret only; null: from everywhere again.</summary>
    static void Forwarding(ServerInstance s, string? secret)
    {
        var on = secret == null ? "false" : "true";
        switch (s.Config.Loader)
        {
            case "paper" or "purpur":
            {
                var old = s.Config.McVersion.Length > 0 && ServerTypes.Compare(s.Config.McVersion, "1.19") < 0;
                var file = old ? Path.Combine(s.Dir, "paper.yml") : Path.Combine(s.Dir, "config", "paper-global.yml");
                if (secret == null && !File.Exists(file)) return;
                string[] at = old ? ["settings", "velocity-support"] : ["proxies", "velocity"];
                var text = File.Exists(file) ? File.ReadAllText(file) : "";
                text = SetYaml(text, [.. at, "enabled"], on);
                text = SetYaml(text, [.. at, "online-mode"], "true");
                text = SetYaml(text, [.. at, "secret"], $"'{secret}'");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                Files.WriteAtomic(file, text);
                break;
            }
            case "neoforge" or "forge" when secret != null:
            {
                var file = Path.Combine(s.Dir, "config", "proxy-compatible-forge.toml");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                Files.WriteAtomic(file, $"[forwarding]\nenabled = true\nmode = \"MODERN\"\nsecret = \"{secret}\"\n");
                break;
            }
        }
    }

    /// <summary>Fabric's mod is told through the server's environment, so its own file stays as it is.</summary>
    internal static Dictionary<string, string> Env(ServerInstance s) =>
        s.Config.Loader != "fabric" || s.Config.Lobby is not { } id || s.Sibling(id) is not { } lobby ? [] : new()
        {
            ["FABRIC_PROXY_SECRET"] = Secret(lobby),
            ["FABRIC_PROXY_HACK_ONLINE_MODE"] = "true",
            ["FABRIC_PROXY_HACK_MESSAGE_CHAIN"] = "true", // without it people are thrown out when they change servers
            ["FABRIC_PROXY_HACK_EARLY_SEND"] = Mods.List(s).Any(m => m.Enabled && Extras.Is(m, "luckperms")) ? "true" : "false",
        };

    /// <summary>
    /// Before a server starts: makes sure it still only takes players from its lobby, whatever happened to its files.
    /// When the lobby is gone, or this is a copy the lobby doesn't know, the server gets its own door back.
    /// </summary>
    internal static async Task PrepareServerAsync(ServerInstance s, IProgress<string> log)
    {
        if (s.Config.Lobby is not { } id) return;
        if (s.Sibling(id) is not { } lobby || !lobby.Config.LobbyServers.Contains(s.Id))
        {
            Leave(s, alsoWhileStarting: true);
            log.Report("The lobby this server was in is gone, so friends join it directly again.");
            return;
        }
        await AddModAsync(s, log, default);
        Write(s, lobby);
    }

    /// <summary>Gives a server its own door back: its account check, its address, and no lobby mod.</summary>
    public static void Leave(ServerInstance s, bool alsoWhileStarting = false)
    {
        if (s.Config.Lobby == null) return;
        using (alsoWhileStarting ? null : s.Exclusive("leaving a lobby"))
        {
            var props = s.Props();
            // Only servers that check accounts get into a lobby, so that's what comes back.
            props.Set("online-mode", "true");
            props.Set("server-ip", s.Config.LobbyWasIp ?? "");
            props.Save(Path.Combine(s.Dir, "server.properties"));
            Forwarding(s, null);
            foreach (var m in ModJars(s)) Mods.Retire(s, m.File);
            s.UpdateConfig(c => (c.Lobby, c.LobbyWasIp) = (null, null));
        }
        s.Push();
    }

    /// <summary>Before a server's folder is deleted: a lobby lets its servers go, a server leaves its lobby's list.</summary>
    public static void Forget(ServerInstance s)
    {
        if (s.Game.Id == Games.Lobby)
        {
            var servers = Servers(s);
            if (servers.FirstOrDefault(m => m.IsRunning) is { } on) throw new InvalidOperationException($"Stop {on.Config.Name} first. Without the lobby, friends join it directly again.");
            foreach (var m in servers) Leave(m);
            s.UpdateConfig(c => c.LobbyServers.Clear());
        }
        else if (s.Config.Lobby is { } id && s.Sibling(id) is { } lobby) lobby.UpdateConfig(c => c.LobbyServers = c.LobbyServers.Where(x => x != s.Id).ToList());
    }

    /// <summary>The lobby and then its servers, one after the other: each needs the processor to itself for a moment.</summary>
    public static async Task StartAllAsync(ServerInstance lobby, IProgress<string> log)
    {
        List<string> failed = [];
        foreach (var s in Servers(lobby).Prepend(lobby).Where(s => !s.IsRunning))
        {
            log.Report($"Starting {s.Config.Name}…");
            try { await s.StartAsync(); }
            catch (Exception e) { failed.Add($"{s.Config.Name}: {e.Message}"); continue; } // the others can still start
            for (var i = 0; i < 300 && s.State == ServerState.Starting; i++) await Task.Delay(1000);
            if (s.State != ServerState.Running) failed.Add($"{s.Config.Name}{(s.Error is { } why ? $": {why}" : " didn't start")}");
        }
        if (failed.Count > 0) throw new InvalidOperationException(string.Join(" ", failed));
        log.Report("Everything is on.");
    }

    public static async Task StopAllAsync(ServerInstance lobby, IProgress<string> log)
    {
        foreach (var s in Servers(lobby).Append(lobby).Where(s => s.IsRunning || s.Asleep))
        {
            log.Report($"Stopping {s.Config.Name}…");
            await s.StopAsync();
        }
        log.Report("Everything is off.");
    }

    // ---------- for the panel ----------

    public sealed record Member(string Id, string Name, string Command, string State, int Players, string Type, string Mc);
    public sealed record Other(string Id, string Name, string? Problem, bool On);
    public sealed record Status(List<Member> Servers, List<Other> Others, bool Stale, string? Mixed);

    public static Status StatusOf(ServerInstance lobby, IEnumerable<ServerInstance> all)
    {
        var servers = Servers(lobby);
        var commands = Commands(servers.Select(s => s.Config.Name));
        var file = Path.Combine(lobby.Dir, Settings);
        var versions = servers.Select(s => s.Config.McVersion).Distinct().ToList();
        return new(
            servers.Select((s, i) => new Member(s.Id, s.Config.Name, commands[i], s.Asleep ? "sleeping" : s.State.ToString().ToLowerInvariant(),
                s.Players.Count, ServerTypes.Find(s.Config.Loader)?.Name ?? s.Config.Loader, s.Config.McVersion)).ToList(),
            all.Where(s => s.IsMinecraft && !servers.Contains(s)).Select(s => new Other(s.Id, s.Config.Name, Unfit(s, lobby.Id), s.IsRunning)).ToList(),
            lobby.IsRunning && File.Exists(file) && File.ReadAllText(file) != Toml(lobby),
            versions.Count > 1 ? $"These servers run different Minecraft versions ({string.Join(", ", versions)}). A friend only gets into the ones that match their own game." : null);
    }

    /// <summary>What a friend needs to know: the lobby's door, and the game that the server behind it runs.</summary>
    internal static ServerInstance? First(ServerInstance lobby) => Servers(lobby).FirstOrDefault();

    // ---------- a value deep in a .yml file ----------

    /// <summary>Sets a nested value and leaves every other line and comment as it was. Missing parts are added.</summary>
    internal static string SetYaml(string text, string[] path, string value)
    {
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        static int Indent(string l) => l.Length - l.TrimStart(' ').Length;
        static bool Blank(string l) => l.TrimStart() is "" or ['#', ..];
        var (from, to, indent) = (0, lines.Count, 0);
        for (var depth = 0; depth < path.Length; depth++)
        {
            // The first line that says something shows how far this part is indented.
            var first = lines.FindIndex(from, to - from, l => !Blank(l) && l != "---");
            if (first >= 0) indent = Indent(lines[first]);
            var last = depth == path.Length - 1;
            var at = lines.FindIndex(from, to - from, l => Indent(l) == indent && Key(l) == path[depth]);
            if (at < 0)
            {
                at = from;
                if (depth == 0) at = to; // a new part of its own goes last
                lines.Insert(at, new string(' ', indent) + path[depth] + ":" + (last ? " " + value : ""));
                (from, to) = (at + 1, at + 1);
            }
            else
            {
                if (last) lines[at] = new string(' ', indent) + path[depth] + ": " + value;
                else if (lines[at].TrimEnd() is var l && !l.EndsWith(':')) lines[at] = new string(' ', indent) + path[depth] + ":"; // "velocity: {}"
                from = at + 1;
                var end = lines.FindIndex(from, l => !Blank(l) && Indent(l) <= indent);
                to = end < 0 ? lines.Count : end;
            }
            indent += 2;
        }
        return string.Join(nl, lines) + nl;

        static string? Key(string l)
        {
            var t = l.TrimStart(' ');
            var colon = t.IndexOf(':');
            return Blank(l) || colon <= 0 ? null : t[..colon].Trim('"', '\'', ' ');
        }
    }
}

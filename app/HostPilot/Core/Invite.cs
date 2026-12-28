using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// "Invite a friend": everything one friend has to do to join this server, in order and in plain words, as a message to
/// paste into a chat and as a page to send. The page is one file that works offline, asks nothing of any website and
/// holds only what the host sees in the preview. HostPilot sends nothing itself.
/// </summary>
public static partial class Invite
{
    /// <param name="Copy">A value the friend copies: the address, a network ID, a password.</param>
    /// <param name="Link">Where the step happens; <paramref name="LinkName"/> is what the button says.</param>
    /// <param name="File">The game file (<see cref="GameFile"/>) is downloaded here.</param>
    public sealed record Step(string Title, string Text, string? Copy = null, string? LinkName = null, string? Link = null, bool File = false);
    /// <summary>
    /// One file with the right Minecraft, the loader, the mods and the server in the list, which the Modrinth App opens.
    /// A link only names each mod's version on Modrinth, and the page makes the file from those.
    /// </summary>
    public sealed record GameFile(string Loader, string Build, List<string> Versions)
    {
        /// <summary>More would make the link too long for a chat message.</summary>
        public const int Most = 100;
    }
    public sealed record Trouble(string Sees, string Do);

    /// <summary>What decides the steps. Address is null while the host still has something to set up.</summary>
    public sealed record Facts(string Name, string Game, string GameName, string Connection, string? Address)
    {
        public string Mc { get; init; } = "";
        public string Loader { get; init; } = "";
        public bool Cracked { get; init; }
        public bool Whitelist { get; init; }
        public bool Sleeps { get; init; }
        /// <summary>Friends need the server's mods on their own PC.</summary>
        public bool NeedsMods { get; init; }
        /// <summary>The address with the server's fingerprint, when friends' mods come by themselves (<see cref="ModSync"/>).</summary>
        public string? SyncAddress { get; init; }
        /// <summary>Set when the invite brings the game file itself, so nobody has to send it along.</summary>
        public GameFile? File { get; init; }
        /// <summary>Tailscale's share link, ZeroTier's network ID or Radmin VPN's network name.</summary>
        public string? Key { get; init; }
        public string? Password { get; init; }
        /// <summary>The port for phones and consoles, when they can play here with this way of connecting.</summary>
        public int? BedrockPort { get; init; }
        /// <summary>The host's PC on its own Wi-Fi, for phones that are there.</summary>
        public string? HomeAddress { get; init; }
        public bool Voice { get; init; }
        /// <summary>The live map's web address, when friends can open it.</summary>
        public string? Map { get; init; }
        /// <summary>Behind a lobby: the other servers, and what to type to go there.</summary>
        public List<(string name, string command)> Others { get; init; } = [];
    }

    /// <summary>The server whose address friends use: the lobby in front of it, or itself.</summary>
    public static ServerInstance Door(ServerInstance s) => s.Config.Lobby is { } id && s.Sibling(id) is { } lobby ? lobby : s;

    /// <summary>The server friends arrive on: the first one behind a lobby, or itself.</summary>
    static ServerInstance Arrive(ServerInstance door) => door.Game.Id == Games.Lobby ? Lobby.First(door) ?? door : door;

    public static async Task<Facts> FactsAsync(ServerInstance s, CancellationToken ct = default)
    {
        var door = Door(s);
        s = Arrive(door);
        var c = s.Config;
        var address = await Connections.AddressAsync(door);
        if (s.IsMinecraft && address?.EndsWith(":25565") == true) address = address[..^6]; // Minecraft's own port needn't be typed
        var p = s.Props();
        var needsMods = s.IsMinecraft && await Mods.FriendsNeedModsAsync(s, ct);
        var extras = Extras.StatusOf(s, address, Extras.HomeAddress());
        var phones = extras.FirstOrDefault(e => e is { Id: Extras.Bedrock, On: true, Address: not null });
        var behind = door == s ? [] : Lobby.Servers(door);
        return new(door.Config.Name, s.Game.Id, s.Game.Name, door.Config.Connection, address)
        {
            Mc = c.McVersion, Loader = ServerTypes.Find(c.Loader)?.Name ?? c.Loader,
            Cracked = s.Cracked, Whitelist = s.IsMinecraft && p.Get("white-list") == "true",
            Sleeps = c.SleepAfterMinutes > 0, NeedsMods = needsMods, SyncAddress = needsMods && door == s ? ModSync.Address(s, address) : null,
            Key = door.Config.InviteKeys.GetValueOrDefault(door.Config.Connection), Password = s.IsMinecraft ? null : c.GamePassword,
            BedrockPort = phones?.Port, HomeAddress = phones?.Local,
            Voice = extras.Any(e => e is { Id: Extras.Voice, On: true, Problem: null }),
            Others = Lobby.Commands(behind.Select(b => b.Config.Name)).Zip(behind, (command, b) => (b.Config.Name, command)).Skip(1).ToList(),
            Map = extras.FirstOrDefault(e => e is { Id: Extras.Map, On: true })?.Address,
        };
    }

    /// <summary>For a link: with the game file in it when friends need one and Modrinth has every part.</summary>
    public static async Task<Facts> WithFileAsync(ServerInstance s, Facts f, CancellationToken ct = default)
    {
        if (!f.NeedsMods) return f;
        try { return f with { File = await Mods.FileInLinkAsync(Arrive(Door(s)), f.SyncAddress != null, ct) }; }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { return f; }
    }

    /// <summary>What the host pasted for this way of connecting, cleaned up; "" clears it. Throws, in words, when it can't be right.</summary>
    public static string CleanKey(string connection, string? raw)
    {
        var key = raw?.Trim() ?? "";
        if (key.Length == 0) return "";
        switch (connection)
        {
            case Connections.Tailscale:
                return key.Length <= 300 && Uri.TryCreate(key, UriKind.Absolute, out var u) && u is { Scheme: "https", IsDefaultPort: true, UserInfo: "" }
                    && (u.Host == "tailscale.com" || u.Host.EndsWith(".tailscale.com", StringComparison.Ordinal))
                    ? u.AbsoluteUri : throw new InvalidOperationException("Paste the link Tailscale gives you when you share this PC. It starts with https://login.tailscale.com.");
            case Connections.ZeroTier:
                return ZeroTierId().IsMatch(key) ? key.ToLowerInvariant() : throw new InvalidOperationException("A ZeroTier network ID is 16 letters and digits, like 8056c2e21c000001.");
            case Connections.Radmin:
                return Games.SafeText(key) ? key : throw new InvalidOperationException("Network names can't contain quotes and must be 64 characters or fewer.");
            default: throw new InvalidOperationException("This way of connecting needs nothing more.");
        }
    }

    [GeneratedRegex("^[0-9a-fA-F]{16}$")] private static partial Regex ZeroTierId();

    public static List<Step> Steps(Facts f)
    {
        var steps = new List<Step>();
        var mc = f.Game == Games.Minecraft;
        switch (f.Connection)
        {
            case Connections.Tailscale:
                steps.Add(new("Install Tailscale", "It's free and connects your PC to the host's PC privately. Sign in with your own Google, Microsoft or Apple account.",
                    LinkName: "Get Tailscale", Link: "https://tailscale.com/download"));
                steps.Add(f.Key != null
                    ? new("Accept the share", "Open this link and accept, signed in with the same account. The host's PC then shows up in your Tailscale.", LinkName: "Accept the share", Link: f.Key)
                    : new("Ask for the share", "Tell the host the email you signed in with. They send you a link back: open it and accept."));
                break;
            case Connections.ZeroTier:
                steps.Add(new("Install ZeroTier", "It's free and puts you and the host on one private network.", LinkName: "Get ZeroTier", Link: "https://www.zerotier.com/download/"));
                steps.Add(new("Join the network", f.Key != null
                    ? "Click the ZeroTier icon next to the clock, choose Join New Network and paste this ID. Then tell the host, who has to let you in."
                    : "Ask the host for the network ID. Click the ZeroTier icon next to the clock, choose Join New Network and paste it. Then tell the host, who has to let you in.", f.Key));
                break;
            case Connections.Radmin:
                steps.Add(new("Install Radmin VPN", "It's free, for Windows, and puts you and the host on one private network.", LinkName: "Get Radmin VPN", Link: "https://www.radmin-vpn.com/"));
                steps.Add(new("Join the network", $"In Radmin VPN, choose Network, then Join Network. {(f.Key != null ? "Paste this name, and ask the host for the password." : "Ask the host for the name and password.")}", f.Key));
                break;
        }
        if (mc)
        {
            var launcher = f.Cracked ? " TLauncher works too." : "";
            steps.Add(f.File != null
                ? new("Get the game file", $"Install the free Modrinth App. Then download this file, open it with that app and press Play. It has Minecraft {f.Mc}, {f.Loader} and {(f.SyncAddress != null ? "the mod AutoModpack, which brings the other mods by itself" : "the server's mods")}, and the server is already in its list.{(!f.Cracked ? "" : f.SyncAddress != null ? $" On TLauncher, install {f.Loader} {f.Mc} and put AutoModpack's .jar in its mods folder." : $" On TLauncher, install {f.Loader} {f.Mc} and ask the host for mods.zip: its jars go in the mods folder.")}",
                    LinkName: "Get the Modrinth App", Link: "https://modrinth.com/app", File: true)
                : f.SyncAddress != null
                ? new("Add one mod: AutoModpack", $"In the free Modrinth App, make a new instance with Minecraft {f.Mc} and {f.Loader}, add the mod AutoModpack to it and start it.{(f.Cracked ? $" On TLauncher, install {f.Loader} {f.Mc} and put the mod's .jar in its mods folder." : "")} It brings all the other mods by itself.",
                    LinkName: "See AutoModpack", Link: "https://modrinth.com/mod/automodpack")
                : f.NeedsMods
                ? new($"Add the mods for Minecraft {f.Mc}", $"The host sends a file ending in .mrpack with this. Install the free Modrinth App, add an instance from that file and start it.{(f.Cracked ? " On TLauncher, install " + f.Loader + " " + f.Mc + " and put the jars from the host's mods.zip in its mods folder." : "")}",
                    LinkName: "Get the Modrinth App", Link: "https://modrinth.com/app")
                : new($"Start Minecraft {f.Mc}", $"Java Edition, exactly this version. In the Minecraft Launcher: Installations, New installation, pick {f.Mc}, Create, Play.{launcher}"));
            if (f.Voice) steps.Add(new("Voice chat, if you want to talk", $"Add the mod Simple Voice Chat for Minecraft {f.Mc}, with {(f.NeedsMods ? f.Loader : "Fabric")}. In the game, press V to pick your microphone. You can join without it.",
                LinkName: "Get Simple Voice Chat", Link: "https://modrinth.com/plugin/simple-voice-chat"));
            if (f.Whitelist) steps.Add(new("Knock first", "The server only lets in people the host said yes to. Your first try is turned away and the host gets a question with your name. After their yes, join again."));
        }
        steps.Add(new(mc ? "Join the server" : $"Join in {f.GameName}", Join(f) + (f.Sleeps && mc ? " If it says the server is waking up, wait a minute and join again." : "")
            + (f.SyncAddress != null ? " It asks to install the server's mods: press Install, then Close game, start it again and join. After that, changes come by themselves." : ""), f.SyncAddress ?? f.Address));
        if (f.Others.Count > 0) steps.Add(new("Go to another server", $"You arrive on the first one. Press T, type one of these and press Enter: {string.Join(", ", f.Others.Select(o => $"/server {o.command} for {o.name}"))}."));
        if (f.Map != null) steps.Add(new("See the world in your browser", "A live map of the world with everyone on it, while the server is on.", LinkName: "Open the map", Link: f.Map));
        if (f.Password is { Length: > 0 } pw) steps.Add(new("Type the password", "The server asks for it when you join.", pw));
        return steps;
    }

    /// <summary>For friends without a PC: their game takes the address and the port apart, and needs no mods.</summary>
    public static List<Step> OnPhone(Facts f)
    {
        if (f.BedrockPort is not { } port || f.Address == null) return [];
        var steps = new List<Step>();
        if (f.Connection is Connections.Tailscale or Connections.ZeroTier)
        {
            var app = f.Connection == Connections.Tailscale ? "Tailscale" : "ZeroTier";
            steps.Add(new($"Install {app} on it", $"The same as step 1 and 2, with the {app} app from your phone's app store. {(f.HomeAddress != null ? $" On the host's own Wi-Fi you can skip this: the server address is {f.HomeAddress} there." : "")}"));
        }
        steps.Add(new("Add the server", "In Minecraft choose Play, then Servers, then Add Server. This is the server address.", Extras.Host(f.Address)));
        steps.Add(new("Fill in the port", $"Type this over the number that's there, then save and join.{(f.Whitelist ? " The host gets a question with your name first." : "")}", port.ToString()));
        steps.Add(new("On an Xbox, PlayStation or Switch", "Consoles can't type an address. Install a free app like MCCompanion or BridgePlay on a phone on the same Wi-Fi and give it the address and port. The server then shows up under Friends or LAN games."));
        return steps;
    }

    static string Join(Facts f) => f.Game switch
    {
        Games.Minecraft when f.File != null => $"Choose Multiplayer and pick {f.Name}. If it isn't there, choose Add Server and paste this address.",
        Games.Minecraft => "Choose Multiplayer, then Add Server, paste this address and press Done. Next time it's still in your list.",
        "valheim" => "Pick your character, choose Join Game, then add a server by its address (called Join IP or Add server) and paste this.",
        "palworld" => "Choose Join Multiplayer Game, paste this in the address box at the bottom and connect.",
        "satisfactory" => "Open Server Manager, choose Add Server and fill in this address. The number after the colon is the port.",
        "enshrouded" => $"Choose Play, then Join, and look for \"{f.Name}\", or add it by this address.",
        "terraria" => "Choose Multiplayer, then Join via IP, pick your character, type this address, then the port: the number after the colon.",
        "zomboid" => "Choose Join, add a server with this address and the port after the colon, and make up a name and a password of your own for it.",
        "rust" => $"Press F1, type client.connect {f.Address} and press Enter.",
        "7dtd" => "Choose Join a Game, then Connect to IP. The number after the colon is the port.",
        _ => "Join by address in the game. The number after the colon is the port.",
    };

    public static List<Trouble> Troubles(Facts f)
    {
        var app = f.Connection switch { Connections.Tailscale => "Tailscale", Connections.ZeroTier => "ZeroTier", Connections.Radmin => "Radmin VPN", _ => null };
        var list = new List<Trouble>
        {
            new(f.Game == Games.Minecraft ? "Connection timed out, or Unknown host" : "It can't find the server",
                app == null ? "Ask the host whether the server is on, and copy the address again." : $"Check that {app} is on and connected. Then ask the host whether their PC and the server are on."),
        };
        if (f.Game != Games.Minecraft) return list;
        list.Add(new("Outdated server, Outdated client or Incompatible", $"You started another Minecraft version. Pick {f.Mc}."));
        if (f.SyncAddress != null) list.Add(new("Missing or mismatched mods", "Close the game, start it again and join: the new mods come by themselves."));
        else if (f.NeedsMods) list.Add(new("Missing or mismatched mods", f.File != null ? "The host changed the mods. Ask for a new invite and get its file." : "Ask the host for a new mod file and add it again."));
        if (f.Whitelist) list.Add(new("You are not whitelisted", "The host has a question with your name now. Once they say yes, join again."));
        if (!f.Cracked) list.Add(new("Failed to verify username, or Invalid session", "Close the game and the launcher, open the launcher again and sign in."));
        return list;
    }

    /// <summary>What the host still has to do before the invite is any use, or null.</summary>
    public static string? Missing(Facts f) => f.Address != null ? null : f.Connection switch
    {
        Connections.Tailscale => "Tailscale isn't connected on this PC, so there's no address yet.",
        Connections.Playit => "Paste playit's address on the Friends page first.",
        Connections.Router => "Open the ports on the Friends page first.",
        _ => "This PC isn't on the network yet, so there's no address. See the Friends page.",
    };

    public static string Message(Facts f)
    {
        var text = new StringBuilder($"Join \"{f.Name}\" ({What(f)})\n");
        var n = 0;
        foreach (var s in Steps(f))
        {
            text.Append($"\n{++n}. {s.Title}: {s.Text}");
            if (s.Copy != null) text.Append($"\n   {s.Copy}");
            if (s.Link != null) text.Append($"\n   {s.Link}");
        }
        if (OnPhone(f) is { Count: > 0 } phone)
        {
            text.Append("\n\nOn a phone, tablet or console instead (Bedrock Edition):");
            foreach (var s in phone) text.Append($"\n- {s.Title}: {s.Text}{(s.Copy != null ? "\n   " + s.Copy : "")}");
        }
        return text.Append('\n').ToString();
    }

    /// <summary>Where the project's website is, once it's published. The page there writes the steps from the link alone.</summary>
    public const string Site = "https://spyalgol-dot.github.io/hostpilot/";

    /// <summary>
    /// The invite as a link: all of it is after the #, which browsers don't send to the website, so it reaches nobody but the
    /// friend. The page (site/invite.js) has its own words and only takes names, addresses and keys from here.
    /// </summary>
    public static string Link(Facts f)
    {
        var flags = string.Concat(new[] { (f.Cracked, "t"), (f.Whitelist, "w"), (f.Sleeps, "s"), (f.NeedsMods, "m"), (f.Voice, "v") }.Where(x => x.Item1).Select(x => x.Item2));
        var d = new JsonObject { ["v"] = 1, ["n"] = f.Name, ["g"] = f.Game, ["c"] = f.Connection, ["a"] = f.Address };
        if (f.Game == Games.Minecraft) { d["mc"] = f.Mc; d["l"] = f.Loader; } else d["gn"] = f.GameName;
        foreach (var (name, value) in new[] { ("f", flags), ("k", f.Key), ("p", f.Password), ("s", f.SyncAddress), ("h", f.HomeAddress), ("m", f.Map) }) if (value is { Length: > 0 }) d[name] = value;
        if (f.File is { } file) (d["q"], d["i"]) = ($"{file.Loader}:{file.Build}", string.Concat(file.Versions));
        if (f.BedrockPort is { } port) d["b"] = port;
        if (f.Others.Count > 0) d["o"] = new JsonArray(f.Others.Select(o => (JsonNode)new JsonArray(o.name, o.command)).ToArray());
        return $"{Site}invite.html#{Convert.ToBase64String(Encoding.UTF8.GetBytes(d.ToJsonString(LinkJson))).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
    }

    static readonly System.Text.Json.JsonSerializerOptions LinkJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static (bool up, DateTime at) _site;
    internal static Func<CancellationToken, Task<string>> SitePage = ct => Http.Client.GetStringAsync(Site + "invite.html", ct);

    /// <summary>True once the invite page is really there: a link to a page that doesn't exist would only confuse a friend.</summary>
    public static async Task<bool> SiteUpAsync(CancellationToken ct = default)
    {
        if (DateTime.UtcNow - _site.at < (_site.up ? TimeSpan.FromHours(6) : TimeSpan.FromMinutes(10))) return _site.up;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        bool up;
        try { up = (await SitePage(limit.Token)).Contains("hostpilot-invite-1", StringComparison.Ordinal); }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { up = false; }
        _site = (up, DateTime.UtcNow);
        return up;
    }

    internal static void ForgetSite() => _site = default;

    static string What(Facts f) => f.Game != Games.Minecraft ? f.GameName : f.NeedsMods ? $"Minecraft {f.Mc} with {f.Loader} mods" : $"Minecraft {f.Mc}";

    /// <summary>The page: one file, no requests. Everything the host typed is encoded, and the page's rules block anything from elsewhere.</summary>
    public static string Page(Facts f, Mods.FriendPack? pack = null)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var help = string.Concat(Troubles(f).Select(t => $"<dt>{E(t.Sees)}</dt><dd>{E(t.Do)}</dd>\n"));
        var phone = OnPhone(f) is { Count: > 0 } p ? $"<h2>On a phone, tablet or console instead</h2>\n<p class=\"what\">That's Minecraft without \"Java Edition\" in its name.</p>\n<ol>\n{List(p)}</ol>\n" : "";
        return PageTop.Replace("{title}", E($"Join {f.Name}")) + $"<h1>Join {E(f.Name)}</h1>\n<p class=\"what\">{E(What(f))}</p>\n<ol>\n{List(Steps(f))}</ol>\n{phone}<h2>If it doesn't work</h2>\n<dl>\n{help}</dl>\n"
            + (pack == null ? "" : $"<script type=\"application/octet-stream\" id=\"game\" data-name=\"{E(FileName(f.Name)[..^5])}.mrpack\">{Convert.ToBase64String(File.ReadAllBytes(pack.File))}</script>\n") + PageEnd;

        string List(List<Step> all)
        {
            var steps = new StringBuilder();
            foreach (var s in all)
            {
                steps.Append($"<li><label><input type=\"checkbox\"><b>{E(s.Title)}</b></label><p>{E(s.Text)}</p>");
                if (s.Copy != null) steps.Append($"<button class=\"copy\" type=\"button\"><code>{E(s.Copy)}</code><span>Copy</span></button>");
                if (s.File && pack != null)
                    steps.Append("<button class=\"go\" type=\"button\" id=\"get\">Download the game file</button> ").Append($"<details><summary>What's in it: {Count(pack.Mods.Count, "mod")}</summary><ul>")
                        .Append(string.Concat(pack.Mods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Select(m => $"<li>{E(m.Name)}{(m.FromHost ? " (from the host's PC)" : "")}</li>")))
                        .Append("</ul><p>Everything else comes from Modrinth, and the Modrinth App checks each file.</p></details>");
                if (s.Link != null) steps.Append($"<a class=\"{(s.File ? "go plain" : "go")}\" href=\"{E(s.Link)}\" target=\"_blank\" rel=\"noopener noreferrer\">{E(s.LinkName!)}</a>");
                steps.Append("</li>\n");
            }
            return steps.ToString();
        }
    }

    const string PageTop = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
        <meta name="referrer" content="no-referrer"><title>{title}</title>
        <style>
        :root { color-scheme: light dark; --bg: #f6f3ee; --card: #fff; --text: #2b2622; --soft: #6b625a; --line: #e2dbd1; --accent: #a8481f; --on: #fff; }
        @media (prefers-color-scheme: dark) { :root { --bg: #1d1a18; --card: #282420; --text: #f1ebe4; --soft: #b5aaa0; --line: #40382f; --accent: #f0a27e; --on: #2b1409; } }
        * { box-sizing: border-box; } body { margin: 0; background: var(--bg); color: var(--text); font: 16px/1.55 system-ui, "Segoe UI", sans-serif; }
        main { max-width: 620px; margin: 0 auto; padding: 32px 18px 48px; } h1 { margin: 0; font-size: 28px; line-height: 1.2; overflow-wrap: anywhere; } h2 { font-size: 18px; margin: 32px 0 8px; }
        .what { margin: 4px 0 22px; color: var(--soft); } ol { list-style: none; counter-reset: n; margin: 0; padding: 0; display: grid; gap: 12px; }
        li { background: var(--card); border: 1px solid var(--line); border-radius: 14px; padding: 16px 18px; counter-increment: n; } li p { margin: 6px 0 12px; color: var(--soft); } li p:last-child { margin-bottom: 0; }
        label { display: flex; gap: 10px; align-items: center; cursor: pointer; } label b::before { content: counter(n) ". "; } input { width: 20px; height: 20px; accent-color: var(--accent); flex: none; }
        li:has(input:checked) { opacity: .6; } .copy, .go { display: inline-flex; gap: 12px; align-items: center; font: inherit; border-radius: 10px; padding: 9px 14px; min-height: 44px; max-width: 100%; cursor: pointer; }
        .copy { background: var(--bg); color: var(--text); border: 1px solid var(--line); } .copy code { overflow-wrap: anywhere; text-align: left; user-select: all; font-size: 15px; } .copy span { color: var(--accent); font-weight: 650; }
        ol ul { margin: 8px 0; padding-left: 20px; color: var(--soft); } ol ul li { background: none; border: 0; padding: 2px 0; } summary { cursor: pointer; padding: 10px 0; } .go.plain { background: var(--bg); color: var(--text); border: 1px solid var(--line); }
        .go { border: 0; background: var(--accent); color: var(--on); text-decoration: none; font-weight: 650; } dt { font-weight: 650; margin-top: 12px; } dd { margin: 2px 0 0; color: var(--soft); }
        :focus-visible { outline: 3px solid var(--accent); outline-offset: 2px; }
        </style></head><body><main>

        """;

    const string PageEnd = """
        </main><script>
        const game = document.getElementById('game');
        if (game) document.getElementById('get').onclick = () => {
          const a = document.createElement('a');
          a.href = URL.createObjectURL(new Blob([Uint8Array.from(atob(game.textContent), c => c.charCodeAt(0))], { type: 'application/x-modrinth-modpack+zip' }));
          a.download = game.dataset.name;
          a.click();
        };
        for (const b of document.querySelectorAll('.copy')) b.onclick = async () => {
          const code = b.querySelector('code'), word = b.querySelector('span');
          let ok = true;
          try { await navigator.clipboard.writeText(code.textContent); }
          catch { getSelection().selectAllChildren(code); ok = document.execCommand('copy'); } // some phones open files without clipboard access
          word.textContent = ok ? 'Copied' : 'Press and hold to copy';
          setTimeout(() => word.textContent = 'Copy', 2500);
        };
        </script></body></html>
        """;

    /// <summary>Saves the page (and the mods, where friends need them) into one folder, and returns that folder.</summary>
    public static async Task<string> SaveAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        var f = await FactsAsync(s, ct);
        s = Arrive(Door(s));
        if (Missing(f) is { } missing) throw new InvalidOperationException(missing);
        // The mods go first: that step clears and fills the folder.
        Mods.FriendPack? made = null;
        if (f.NeedsMods)
            try { made = await Mods.PackForFriendsAsync(s, log, (f.Name, f.SyncAddress ?? f.Address!), f.SyncAddress != null, ct); }
            catch (Exception e) when (f.SyncAddress != null && (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))) { } // Modrinth is away: the steps work without the file
        var inside = made != null && new FileInfo(made.File).Length <= MostInPage;
        if (inside) f = f with { File = new("", "", []) };
        var pack = made != null && !inside;
        var dir = made?.Dir ?? Path.Combine(Paths.Root, "friend-packs", s.Id);
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "Join *.html")) File.Delete(old); // the server may have been renamed
        await File.WriteAllTextAsync(Path.Combine(dir, FileName(f.Name)), Page(f, inside ? made : null), new UTF8Encoding(false), ct);
        var zip = made != null && f.Cracked && f.SyncAddress == null; // the only friends who can't use the page's file
        if (!pack) foreach (var old in Directory.GetFiles(dir, "*.mrpack").Concat(zip ? [] : [Path.Combine(dir, "mods.zip")])) File.Delete(old);
        log.Report(pack ? "Send your friend the page and the .mrpack file. mods.zip is only for TLauncher." : zip ? "Send your friend this page: the mods are in it. mods.zip is only for TLauncher."
            : inside ? "Send your friend this page. It has everything in it." : "Send your friend this page.");
        return dir;
    }

    /// <summary>A page a chat app still takes; a bigger pack goes next to it.</summary>
    const int MostInPage = 7 << 20;

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    internal static string FileName(string server)
    {
        var name = NotInFileNames().Replace(server, " ").Trim(' ', '.');
        return $"Join {(name.Length == 0 ? "the server" : name)}.html";
    }

    [GeneratedRegex("""[\x00-\x1f<>:"/\\|?*]+""")] private static partial Regex NotInFileNames();
}

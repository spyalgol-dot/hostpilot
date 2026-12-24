using System.Net;
using System.Text;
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
    public sealed record Step(string Title, string Text, string? Copy = null, string? LinkName = null, string? Link = null);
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
        /// <summary>Tailscale's share link, ZeroTier's network ID or Radmin VPN's network name.</summary>
        public string? Key { get; init; }
        public string? Password { get; init; }
    }

    public static async Task<Facts> FactsAsync(ServerInstance s, CancellationToken ct = default)
    {
        var c = s.Config;
        var address = await Connections.AddressAsync(s);
        if (s.IsMinecraft && address?.EndsWith(":25565") == true) address = address[..^6]; // Minecraft's own port needn't be typed
        var p = s.Props();
        return new(c.Name, s.Game.Id, s.Game.Name, c.Connection, address)
        {
            Mc = c.McVersion, Loader = ServerTypes.Find(c.Loader)?.Name ?? c.Loader,
            Cracked = s.IsMinecraft && p.Get("online-mode") == "false", Whitelist = s.IsMinecraft && p.Get("white-list") == "true",
            Sleeps = c.SleepAfterMinutes > 0, NeedsMods = s.IsMinecraft && await Mods.FriendsNeedModsAsync(s, ct),
            Key = c.InviteKeys.GetValueOrDefault(c.Connection), Password = s.IsMinecraft ? null : c.GamePassword,
        };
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
            steps.Add(f.NeedsMods
                ? new($"Add the mods for Minecraft {f.Mc}", $"The host sends a file ending in .mrpack with this. Install the free Modrinth App, add an instance from that file and start it.{(f.Cracked ? " On TLauncher, install " + f.Loader + " " + f.Mc + " and put the jars from the host's mods.zip in its mods folder." : "")}",
                    LinkName: "Get the Modrinth App", Link: "https://modrinth.com/app")
                : new($"Start Minecraft {f.Mc}", $"Java Edition, exactly this version. In the Minecraft Launcher: Installations, New installation, pick {f.Mc}, Create, Play.{launcher}"));
            if (f.Whitelist) steps.Add(new("Get on the list", "Send the host your exact Minecraft name. Only people on the server's list can join."));
        }
        steps.Add(new(mc ? "Join the server" : $"Join in {f.GameName}", Join(f) + (f.Sleeps && mc ? " If it says the server is waking up, wait a minute and join again." : ""),
            f.Address));
        if (f.Password is { Length: > 0 } pw) steps.Add(new("Type the password", "The server asks for it when you join.", pw));
        return steps;
    }

    static string Join(Facts f) => f.Game switch
    {
        Games.Minecraft => "Choose Multiplayer, then Add Server, paste this address and press Done. Next time it's still in your list.",
        "valheim" => "Pick your character, choose Join Game, then add a server by its address (called Join IP or Add server) and paste this.",
        "palworld" => "Choose Join Multiplayer Game, paste this in the address box at the bottom and connect.",
        "satisfactory" => "Open Server Manager, choose Add Server and fill in this address. The number after the colon is the port.",
        "enshrouded" => $"Choose Play, then Join, and look for \"{f.Name}\", or add it by this address.",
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
        if (f.NeedsMods) list.Add(new("Missing or mismatched mods", "Ask the host for a new mod file and add it again."));
        if (f.Whitelist) list.Add(new("You are not whitelisted", "Send the host your Minecraft name, spelled exactly like in the game."));
        if (!f.Cracked) list.Add(new("Failed to verify username, or Invalid session", "Close the game and the launcher, open the launcher again and sign in."));
        return list;
    }

    /// <summary>What the host still has to do before the invite is any use, or null.</summary>
    public static string? Missing(Facts f) => f.Address != null ? null : f.Connection switch
    {
        Connections.Tailscale => "Tailscale isn't connected on this PC, so there's no address yet.",
        Connections.Playit => "Paste playit's address under How friends join first.",
        Connections.Router => "Open the ports under How friends join first.",
        _ => "This PC isn't on the network yet, so there's no address. See How friends join.",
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
        return text.Append('\n').ToString();
    }

    static string What(Facts f) => f.Game != Games.Minecraft ? f.GameName : f.NeedsMods ? $"Minecraft {f.Mc} with {f.Loader} mods" : $"Minecraft {f.Mc}";

    /// <summary>The page: one file, no requests. Everything the host typed is encoded, and the page's rules block anything from elsewhere.</summary>
    public static string Page(Facts f)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var steps = new StringBuilder();
        foreach (var s in Steps(f))
        {
            steps.Append($"<li><label><input type=\"checkbox\"><b>{E(s.Title)}</b></label><p>{E(s.Text)}</p>");
            if (s.Copy != null) steps.Append($"<button class=\"copy\" type=\"button\"><code>{E(s.Copy)}</code><span>Copy</span></button>");
            if (s.Link != null) steps.Append($"<a class=\"go\" href=\"{E(s.Link)}\" target=\"_blank\" rel=\"noopener noreferrer\">{E(s.LinkName!)}</a>");
            steps.Append("</li>\n");
        }
        var help = string.Concat(Troubles(f).Select(t => $"<dt>{E(t.Sees)}</dt><dd>{E(t.Do)}</dd>\n"));
        return PageTop.Replace("{title}", E($"Join {f.Name}")) + $"<h1>Join {E(f.Name)}</h1>\n<p class=\"what\">{E(What(f))}</p>\n<ol>\n{steps}</ol>\n<h2>If it doesn't work</h2>\n<dl>\n{help}</dl>\n" + PageEnd;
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
        .go { background: var(--accent); color: var(--on); text-decoration: none; font-weight: 650; } dt { font-weight: 650; margin-top: 12px; } dd { margin: 2px 0 0; color: var(--soft); }
        :focus-visible { outline: 3px solid var(--accent); outline-offset: 2px; }
        </style></head><body><main>

        """;

    const string PageEnd = """
        </main><script>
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
        if (Missing(f) is { } missing) throw new InvalidOperationException(missing);
        // The mods go first: that step clears and fills the folder.
        var dir = f.NeedsMods ? await Mods.FriendPackAsync(s, log, ct) : Path.Combine(Paths.Root, "friend-packs", s.Id);
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "Join *.html")) File.Delete(old); // the server may have been renamed
        await File.WriteAllTextAsync(Path.Combine(dir, FileName(f.Name)), Page(f), new UTF8Encoding(false), ct);
        log.Report(f.NeedsMods ? "Send your friend the page and the .mrpack file. mods.zip is only for TLauncher." : "Send your friend this page.");
        return dir;
    }

    internal static string FileName(string server)
    {
        var name = NotInFileNames().Replace(server, " ").Trim(' ', '.');
        return $"Join {(name.Length == 0 ? "the server" : name)}.html";
    }

    [GeneratedRegex("""[\x00-\x1f<>:"/\\|?*]+""")] private static partial Regex NotInFileNames();
}

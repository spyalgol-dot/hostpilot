using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HostPilot.Core;

/// <summary>
/// The ways friends can reach a server, all free. Tailscale stays the default (private, and it tells HostPilot
/// who each player is). The others are for friends who won't install Tailscale:
/// <list type="bullet">
/// <item>playit.gg: a free tunnel. Friends need nothing installed; they join an address like name.joinmc.link.</item>
/// <item>ZeroTier / Radmin VPN: free virtual LANs, like Tailscale. Friends install the same app and join your network.</item>
/// <item>Open router ports: UPnP asks the home router to forward the game's ports. Friends join your internet address.
/// Doesn't work when the internet provider shares one address between homes (carrier-grade NAT).</item>
/// </list>
/// HostPilot doesn't install or sign in to any of these: it finds them on this PC and shows the address to share.
/// </summary>
public static class Connections
{
    public const string Tailscale = "tailscale", Playit = "playit", ZeroTier = "zerotier", Radmin = "radmin", Router = "router";
    public static readonly string[] All = [Tailscale, Playit, ZeroTier, Radmin, Router];

    public static bool Known(string? id) => id != null && All.Contains(id);

    /// <summary>Anyone on the internet who has the address can reach the server (not just friends in your network).</summary>
    public static bool IsPublic(string id) => id is Playit or Router;

    /// <summary>
    /// A cracked Minecraft server (online-mode=false) trusts whatever name a player types. HostPilot keeps that safe
    /// by only letting Tailscale (or LAN) devices in and locking names to Tailscale accounts. playit.gg makes every
    /// player look like they're on this PC and router ports let in the whole internet, so neither can tell players
    /// apart: anyone could join as you. Returns the reason, or null when the choice is fine.
    /// </summary>
    public static string? Blocked(ServerInstance s, string id) =>
        IsPublic(id) && s.Cracked
            ? "This server lets players join without a Minecraft account, so anyone who finds a public address could join as you. " +
              "Use Tailscale, ZeroTier or Radmin VPN for it, or switch off \"Let TLauncher players in\" on the Friends page first."
            : null;

    public sealed record Option(string Id, string Name, bool Installed, bool Running, string? Ip, string Free, string? Blocked);

    /// <summary>What's on this PC right now, for one server (Blocked depends on the server).</summary>
    public static async Task<List<Option>> DetectAsync(ServerInstance s)
    {
        var ts = HostPilot.Core.Tailscale.Installed ? await HostPilot.Core.Tailscale.StatusAsync() : null;
        var nics = Adapters();
        var zt = nics.FirstOrDefault(n => n.desc.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase));
        var rad = nics.FirstOrDefault(n => n.desc.Contains("Radmin VPN", StringComparison.OrdinalIgnoreCase));
        return
        [
            new(Tailscale, "Tailscale", HostPilot.Core.Tailscale.Installed, ts?.Running == true, ts?.SelfIps.FirstOrDefault(i => i.Contains('.')),
                "Free for personal use. Friends install Tailscale and you share this PC with them.", Blocked(s, Tailscale)),
            new(Playit, "playit.gg", PlayitInstalled(), PlayitRunning(), null,
                s.Game.PlayitTunnel != null
                    ? $"Free plan has a {s.Game.PlayitTunnel} tunnel type. Friends install nothing."
                    : $"playit's free plan has no tunnel type for {s.Game.Name}; its custom TCP/UDP tunnels need playit Premium.",
                Blocked(s, Playit)),
            new(ZeroTier, "ZeroTier", zt.desc != null, zt.ip != null, zt.ip,
                "Free plan: one network, up to 10 devices, for personal use. Friends install ZeroTier and join your network.", Blocked(s, ZeroTier)),
            new(Radmin, "Radmin VPN", rad.desc != null, rad.ip != null, rad.ip,
                "Free, Windows only. Friends install Radmin VPN and join your network by name and password.", Blocked(s, Radmin)),
            new(Router, "Open ports on my router", true, s.Config.RouterPortsOpen, s.Config.RouterPortsOpen ? s.Config.PublicAddress : null,
                "Free, nothing to install. Needs UPnP on your router, and doesn't work if your provider shares your internet address.",
                Blocked(s, Router)),
        ];
    }

    /// <summary>The address to give friends for this server, or null when the host still has a step to do.</summary>
    public static async Task<string?> AddressAsync(ServerInstance s)
    {
        var port = s.Port;
        switch (s.Config.Connection)
        {
            case Playit:
                return string.IsNullOrWhiteSpace(s.Config.PublicAddress) ? null : s.Config.PublicAddress;
            case Router:
                return s.Config.RouterPortsOpen && s.Config.PublicAddress is { Length: > 0 } wan ? $"{wan}:{port}" : null;
            case ZeroTier or Radmin:
                var opts = await DetectAsync(s);
                return opts.First(o => o.Id == s.Config.Connection).Ip is { } ip ? $"{ip}:{port}" : null;
            default:
                var ts = HostPilot.Core.Tailscale.Installed ? await HostPilot.Core.Tailscale.StatusAsync() : null;
                return ts?.DnsName is { Length: > 0 } dns ? $"{dns.TrimEnd('.')}:{port}" : null;
        }
    }

    /// <summary>A playit address as the host pasted it: a host name with an optional port, nothing else.</summary>
    public static string? CleanAddress(string? raw)
    {
        var a = raw?.Trim() ?? "";
        if (a.Length == 0) return "";
        if (a.Contains("://")) a = a[(a.IndexOf("://", StringComparison.Ordinal) + 3)..];
        a = a.TrimEnd('/');
        return a.Length <= 253 && System.Text.RegularExpressions.Regex.IsMatch(a, @"^[A-Za-z0-9.-]+(:\d{1,5})?$") ? a : null;
    }

    /// <summary>Asks the router to forward this server's ports to this PC and remembers the internet address.</summary>
    public static async Task<string> OpenRouterAsync(ServerInstance s)
    {
        if (Blocked(s, Router) is { } why) throw new InvalidOperationException(why);
        var wan = await Upnp.OpenAsync(s.Ports.Select(p => (p.port, p.proto)), $"HostPilot {s.Config.Name}");
        if (wan != null && IPAddress.TryParse(wan, out var ip) && HostPilot.Core.Tailscale.IsSharedOrPrivate(ip))
        {
            await Upnp.CloseAsync(s.Ports.Select(p => (p.port, p.proto)));
            var cgnat = ip.GetAddressBytes() is [100, var b, ..] && (b & 0xC0) == 64;
            throw new InvalidOperationException((cgnat
                ? "Your internet provider shares one internet address between many homes (\"carrier-grade NAT\"), so opened ports can't reach you. "
                : "Your router is behind another router (often your provider's modem), so ports opened on it can't reach you. ")
                + "Use playit.gg, ZeroTier or Radmin VPN instead.");
        }
        s.UpdateConfig(c => { c.RouterPortsOpen = true; c.PublicAddress = wan; });
        return wan ?? "";
    }

    public static async Task CloseRouterAsync(ServerInstance s, IEnumerable<(int port, string proto)>? ports = null)
    {
        await Upnp.CloseAsync(ports ?? s.Ports.Select(p => (p.port, p.proto)));
        s.UpdateConfig(c => { c.RouterPortsOpen = false; if (c.Connection == Router) c.PublicAddress = null; });
    }

    /// <summary>An address only friends can reach: at home, or on Tailscale, ZeroTier, Radmin VPN (26.x) or Hamachi (25.x). Never the open internet.</summary>
    public static bool IsFriendAddress(IPAddress ip) =>
        ip.AddressFamily == AddressFamily.InterNetwork && (HostPilot.Core.Tailscale.IsSharedOrPrivate(ip) || ip.GetAddressBytes()[0] is 25 or 26);

    /// <summary>One of this PC's networks that friends can be on. Vpn: only the host's own group is on it, and it encrypts.</summary>
    public sealed record Network(string Name, IPAddress Ip, bool Vpn);

    /// <summary>This PC's addresses on those networks. A 25.x or 26.x address only counts on the VPN's own adapter.</summary>
    public static List<Network> FriendNetworks() =>
        Adapters().Where(a => a.ip != null)
            .Select(a => (a.desc, vpn: Vpns.FirstOrDefault(v => a.desc.Contains(v, StringComparison.OrdinalIgnoreCase)), ip: IPAddress.Parse(a.ip!)))
            .Where(a => HostPilot.Core.Tailscale.IsSharedOrPrivate(a.ip) || (a.vpn != null && IsFriendAddress(a.ip)))
            // Virtual switches of Docker, WSL and Hyper-V lead nowhere for a friend.
            .Where(a => !Virtual.Any(v => a.desc.Contains(v, StringComparison.OrdinalIgnoreCase)))
            .Select(a => new Network(a.vpn ?? "Home network", a.ip, a.vpn != null)).DistinctBy(n => n.Ip)
            .OrderByDescending(n => n.Vpn).Take(8).ToList();

    static readonly string[] Vpns = ["Tailscale", "ZeroTier", "Radmin VPN", "Hamachi"];
    static readonly string[] Virtual = ["vEthernet", "Hyper-V", "docker", "VirtualBox", "VMware", "virbr", "br-", "veth", "podman"];

    public static List<IPAddress> FriendAddresses() => FriendNetworks().Select(n => n.Ip).ToList();

    static List<(string desc, string? ip)> Adapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Select(n => (Named(n),
                    n.OperationalStatus == OperationalStatus.Up
                        ? n.GetIPProperties().UnicastAddresses
                            // 169.254.x.x: the adapter is there but hasn't joined a network yet.
                            .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
                            ?.Address.ToString()
                        : null))
                .Select(t => ((string desc, string? ip))t)
                .ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>Windows describes an adapter; Linux only has its short name, and ZeroTier's is "zt" and its network's letters.</summary>
    static string Named(NetworkInterface n) => OperatingSystem.IsWindows() ? $"{n.Description} {n.Name}"
        : n.Name.StartsWith("zt", StringComparison.Ordinal) ? $"ZeroTier {n.Name}" : n.Name;

    static readonly string[] PlayitProcesses = ["playit", "playitd", "playit-cli"];

    static bool PlayitRunning() => PlayitProcesses.Any(n =>
    {
        var found = Process.GetProcessesByName(n);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    });

    static bool PlayitInstalled() => PlayitRunning()
        || Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "playit_gg"))
        || Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "playit_gg"));
}

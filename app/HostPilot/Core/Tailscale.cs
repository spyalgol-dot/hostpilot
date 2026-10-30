using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Reads the local Tailscale client (never changes its settings): this PC's address for the invite card,
/// who is behind each 100.x address (used to lock player names), and whether a friend's link is direct or relayed.
/// </summary>
public static partial class Tailscale
{
    public sealed record Peer(string UserId, string User, bool Online, bool Direct, string? Relay);

    public sealed record State(bool Running, string? DnsName, string[] SelfIps, string? SelfUserId, string? SelfUser,
        Dictionary<string, Peer> ByIp);

    static State? _state;
    static DateTime _at;

    static string? Exe()
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        return File.Exists(exe) ? exe : null;
    }

    public static bool Installed => Exe() != null;

    /// <summary>Cached for 30 s unless fresh is asked for.</summary>
    public static async Task<State?> StatusAsync(bool fresh = false)
    {
        if (!fresh && _state != null && DateTime.UtcNow - _at < TimeSpan.FromSeconds(30)) return _state;
        var json = await RunAsync("status", "--json");
        _state = json == null ? null : Parse(json);
        _at = DateTime.UtcNow;
        return _state;
    }

    public static State? Cached => _state;

    internal static void Use(State s) => (_state, _at) = (s, DateTime.UtcNow); // tests

    public static State Parse(string json)
    {
        var d = JsonNode.Parse(json)!;
        var users = new Dictionary<string, string>();
        if (d["User"] is JsonObject u)
            foreach (var (id, user) in u)
                users[id] = (string?)user?["DisplayName"] ?? (string?)user?["LoginName"] ?? id;
        string? Name(JsonNode? n) => n?["UserID"]?.ToString() is { } id ? users.GetValueOrDefault(id, id) : null;

        var byIp = new Dictionary<string, Peer>();
        if (d["Peer"] is JsonObject peers)
            foreach (var (_, p) in peers)
            {
                if (p == null) continue;
                var peer = new Peer(p["UserID"]?.ToString() ?? "", Name(p) ?? "?", (bool?)p["Online"] == true,
                    !string.IsNullOrEmpty((string?)p["CurAddr"]), (string?)p["Relay"]);
                foreach (var ip in p["TailscaleIPs"]?.AsArray() ?? []) byIp[(string)ip!] = peer;
            }
        var self = d["Self"];
        return new State(
            (string?)d["BackendState"] == "Running",
            ((string?)self?["DNSName"])?.TrimEnd('.'),
            self?["TailscaleIPs"]?.AsArray().Select(i => (string)i!).ToArray() ?? [],
            self?["UserID"]?.ToString(),
            Name(self),
            byIp);
    }

    /// <summary>One ping: (direct?, milliseconds, "via" text). Pinging also nudges Tailscale to find a direct path.</summary>
    public static async Task<(bool direct, int? ms, string via)?> PingAsync(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out _)) return null;
        var output = await RunAsync("ping", "--c", "1", "--timeout", "3s", ip);
        if (output == null) return null;
        var m = PongRegex().Match(output);
        if (!m.Success) return (false, null, "no answer");
        var via = m.Groups[1].Value;
        return (!via.StartsWith("DERP"), int.Parse(m.Groups[2].Value), via);
    }

    [GeneratedRegex(@"via (\S+) in (\d+)")]
    private static partial Regex PongRegex();

    // ---------- making connections direct ----------

    public sealed record Check(bool Udp, bool HardNat, string? PortMapping, string? NearestRelay, double? RelayMs, string Verdict, bool Good,
        string? Firewall = null, string? PublicIp = null, string? RouterWan = null, bool SharedAddress = false);

    static Check? _check;
    static DateTime _checkedAt;

    /// <summary>
    /// "tailscale netcheck" in plain words: can friends reach this PC directly, or only through a relay
    /// (the extra ping)? Cached for 10 minutes; it takes a few seconds.
    /// </summary>
    public static async Task<Check?> CheckAsync(bool fresh = false)
    {
        if (!fresh && _check != null && DateTime.UtcNow - _checkedAt < TimeSpan.FromMinutes(10)) return _check;
        var text = await RunAsync("netcheck");
        if (text == null) return null;
        _check = Judge(ParseCheck(text) with { Firewall = await ThirdPartyFirewallAsync() }, await RouterWanAsync());
        _checkedAt = DateTime.UtcNow;
        return _check;
    }

    public static Check ParseCheck(string text)
    {
        string? Field(string name) => Regex.Match(text, $@"\* {name}: (.+)") is { Success: true } m ? m.Groups[1].Value.Trim() : null;
        var udp = Field("UDP") == "true";
        var hard = Field("MappingVariesByDestIP") == "true";
        var mapping = Field("PortMapping") is { Length: > 0 } pm ? pm : null;
        var relay = Field("Nearest DERP");
        var ms = Regex.Match(text, @"- \w+: ([\d.]+)ms") is { Success: true } lm ? double.Parse(lm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : (double?)null;
        var publicIp = Regex.Match(Field("IPv4") ?? "", @"yes, ([\d.]+):") is { Success: true } im ? im.Groups[1].Value : null;
        var (good, verdict) = (udp, hard, mapping) switch
        {
            (false, _, _) => (false, "UDP is blocked here, so every friend goes through a relay. Allow Tailscale through your firewall or antivirus (Norton's firewall included)."),
            (_, true, null) => (false, "Your router changes ports for every connection (a \"hard NAT\"), so friends often end up relayed. Turn on UPnP in your router's settings and Tailscale can open a direct path."),
            (_, _, { } how) => (true, $"Your router lets Tailscale open a port ({how}), so friends can connect straight to you."),
            _ => (true, "Your network allows direct connections."),
        };
        return new Check(udp, hard, mapping, relay, ms, verdict, good, PublicIp: publicIp);
    }

    /// <summary>
    /// The router's own idea of its internet address decides the rest: if that is a shared (100.64/10) or private
    /// address, or not the address the internet sees, the internet provider puts several homes behind one
    /// address (carrier-grade NAT). Then nothing at home can let friends in, and opening router ports does nothing.
    /// </summary>
    public static Check Judge(Check c, string? routerWan)
    {
        if (routerWan == null || !System.Net.IPAddress.TryParse(routerWan, out var wan)) return c;
        var shared = IsSharedOrPrivate(wan) || (c.PublicIp != null && c.PublicIp != routerWan);
        if (!shared) return c with { RouterWan = routerWan };
        return c with
        {
            RouterWan = routerWan, SharedAddress = true, Good = false,
            Verdict = "Your internet provider shares one internet address between many homes (\"carrier-grade NAT\"), " +
                      "so friends can't connect straight to this PC, whatever you change at home. They go through a relay instead.",
        };
    }

    public static bool IsSharedOrPrivate(System.Net.IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 100 && (b[1] & 0xC0) == 64) || (b[0] == 172 && (b[1] & 0xF0) == 16)
                                 || (b[0] == 192 && b[1] == 168));
    }

    /// <summary>
    /// Asks the home router over UPnP what it thinks its internet address is (read-only: finds the router with an
    /// SSDP search, reads its device description, calls GetExternalIPAddress). Null when there's no UPnP router.
    /// </summary>
    public static async Task<string?> RouterWanAsync()
    {
        try
        {
            using var udp = new System.Net.Sockets.UdpClient(0);
            var search = System.Text.Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n");
            await udp.SendAsync(search, new System.Net.IPEndPoint(System.Net.IPAddress.Parse("239.255.255.250"), 1900));
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var reply = System.Text.Encoding.ASCII.GetString((await udp.ReceiveAsync(wait.Token)).Buffer);
            var location = Regex.Match(reply, @"(?im)^location:\s*(\S+)").Groups[1].Value;
            if (!Uri.TryCreate(location, UriKind.Absolute, out var loc) || !IsSharedOrPrivate(System.Net.IPAddress.Parse(loc.Host))) return null;

            var desc = await Http.Client.GetStringAsync(loc, wait.Token);
            var svc = Regex.Match(desc, @"<serviceType>(urn:schemas-upnp-org:service:WAN(?:IP|PPP)Connection:\d)</serviceType>.*?<controlURL>([^<]+)</controlURL>", RegexOptions.Singleline);
            if (!svc.Success) return null;
            var type = svc.Groups[1].Value;
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(loc, svc.Groups[2].Value))
            {
                Content = new StringContent(
                    $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                    $"<s:Body><u:GetExternalIPAddress xmlns:u=\"{type}\"/></s:Body></s:Envelope>", System.Text.Encoding.UTF8, "text/xml"),
            };
            req.Headers.Add("SOAPAction", $"\"{type}#GetExternalIPAddress\"");
            using var res = await Http.Client.SendAsync(req, wait.Token);
            return Regex.Match(await res.Content.ReadAsStringAsync(wait.Token), @"<NewExternalIPAddress>([^<]+)<").Groups[1].Value is { Length: > 0 } ip ? ip : null;
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException or HttpRequestException or FormatException)
        {
            return null;
        }
    }

    static readonly HashSet<string> _nudging = [];
    /// <summary>Per friend: failed tries in a row, and when to try again.</summary>
    static readonly Dictionary<string, (int fails, DateTime next)> _nudgeBackoff = [];

    /// <summary>
    /// Keeps pinging a relayed friend until Tailscale finds a direct path (it punches through both routers),
    /// which is what takes their ping from relay-level to "next door". Tiny packets; one at a time per friend.
    /// Behind carrier-grade NAT it rarely works, so each failed try waits twice as long (1 min … 30 min) instead of
    /// pinging every relayed friend non-stop; going direct resets it.
    /// </summary>
    public static void NudgeDirect(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out _)) return;
        lock (_nudging)
        {
            if (_nudgeBackoff.TryGetValue(ip, out var b) && DateTime.UtcNow < b.next) return;
            if (!_nudging.Add(ip)) return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var output = await RunAsync(TimeSpan.FromSeconds(60), "ping", "--until-direct", "--c", "20", "--timeout", "2s", ip) ?? "";
                var direct = PongRegex().Matches(output).LastOrDefault() is { } last && !last.Groups[1].Value.StartsWith("DERP");
                lock (_nudging)
                {
                    var fails = direct ? 0 : (_nudgeBackoff.TryGetValue(ip, out var b) ? b.fails : 0) + 1;
                    _nudgeBackoff[ip] = (fails, DateTime.UtcNow + NudgeWait(fails));
                }
            }
            finally { lock (_nudging) _nudging.Remove(ip); }
        });
    }

    internal static TimeSpan NudgeWait(int fails) => fails == 0 ? TimeSpan.Zero : TimeSpan.FromMinutes(Math.Min(30, 1 << Math.Min(fails - 1, 5)));

    /// <summary>
    /// Pings a friend until Tailscale finds a direct path or gives up (about 30 s): the "Connect directly" button.
    /// Returns whether it went direct and the last answer, e.g. "1.2.3.4:41641 in 18ms" or "DERP(jnb) in 110ms".
    /// </summary>
    public static async Task<(bool direct, string? via)> ForceDirectAsync(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out _)) return (false, null);
        var output = await RunAsync(TimeSpan.FromSeconds(45), "ping", "--until-direct", "--c", "15", "--timeout", "3s", ip) ?? "";
        var last = PongRegex().Matches(output).LastOrDefault();
        if (last == null) return (false, null);
        var via = last.Groups[1].Value;
        return (!via.StartsWith("DERP"), $"{via} in {last.Groups[2].Value} ms");
    }

    /// <summary>The firewall Windows reports when it isn't its own (Norton, McAfee, …): those often drop friends' direct packets.</summary>
    public static async Task<string?> ThirdPartyFirewallAsync()
    {
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName FirewallProduct).displayName\"")
            { RedirectStandardOutput = true, CreateNoWindow = true, UseShellExecute = false };
        try
        {
            using var p = Process.Start(psi)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var names = (await p.StandardOutput.ReadToEndAsync(timeout.Token)).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return names.FirstOrDefault(n => !n.Contains("Windows", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is OperationCanceledException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Opens the Tailscale app so the user can sign in or reconnect (HostPilot never changes its settings).</summary>
    public static void OpenApp()
    {
        var gui = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale-ipn.exe");
        if (File.Exists(gui)) Process.Start(new ProcessStartInfo(gui) { UseShellExecute = true });
    }

    static Task<string?> RunAsync(params string[] args) => RunAsync(TimeSpan.FromSeconds(8), args);

    static async Task<string?> RunAsync(TimeSpan limit, params string[] args)
    {
        var exe = Exe();
        if (exe == null) return null;
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            using var timeout = new CancellationTokenSource(limit);
            var output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return output;
        }
        catch (Exception e) when (e is OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The Tailscale account behind an address, or this PC's own account for local connections.</summary>
    public static (string? userId, string? user) Who(string? ip)
    {
        var s = _state;
        if (s == null || ip == null || !System.Net.IPAddress.TryParse(ip, out var addr)) return (null, null);
        ip = addr.ToString(); // Java writes IPv6 in full, Tailscale shortens it
        if (System.Net.IPAddress.IsLoopback(addr) || s.SelfIps.Contains(ip) || IsOwnAddress(ip)) return (s.SelfUserId, s.SelfUser);
        return s.ByIp.TryGetValue(ip, out var p) ? (p.UserId, p.User) : (null, null);
    }

    static bool IsOwnAddress(string ip) =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Any(a => a.Address.ToString() == ip);
}

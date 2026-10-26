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

    static async Task<string?> RunAsync(params string[] args)
    {
        var exe = Exe();
        if (exe == null) return null;
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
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

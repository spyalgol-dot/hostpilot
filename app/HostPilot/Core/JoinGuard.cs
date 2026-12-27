using System.Net;

namespace HostPilot.Core;

/// <summary>
/// "Who can join" for servers without the HostPilot Link mod. The mod turns people away before they're in; here the server
/// says in its log who comes from where, and someone who shouldn't be in is kicked the moment that line appears.
/// </summary>
public static class JoinGuard
{
    /// <summary>Why this player can't be here, or null.</summary>
    internal static string? Refuse(string name, string ip, bool tailscaleOnly, IReadOnlyDictionary<string, string> locks, Func<string, string?> userOf)
    {
        if (!IPAddress.TryParse(ip, out var address)) return null;
        var user = userOf(ip);
        // A name this PC knows an account for is on Tailscale, whatever the address looks like.
        if (tailscaleOnly && user == null && !IPAddress.IsLoopback(address) && !Tailnet(address)) return "This server only accepts players over Tailscale.";
        if (!locks.TryGetValue(name.ToLowerInvariant(), out var owner)) return null;
        if (user == null) return "HostPilot couldn't confirm who you are yet. Wait a minute and join again.";
        return string.Equals(owner, user, StringComparison.OrdinalIgnoreCase) ? null : $"The name {name} belongs to someone else on this server.";
    }

    /// <summary>100.64.0.0/10, or fd7a:115c:a1e0::/48.</summary>
    static bool Tailnet(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b.Length == 4 ? b[0] == 100 && (b[1] & 0xC0) == 64 : b.AsSpan().StartsWith<byte>([0xfd, 0x7a, 0x11, 0x5c, 0xa1, 0xe0]);
    }

    public static async Task CheckAsync(ServerInstance s, string name, string ip)
    {
        if (s.Config.Connection != Connections.Tailscale || !PlayerLines.IsName(name)) return;
        var only = s.Config.TailscaleOnly && s.Props().Get("online-mode") == "false" && Tailscale.Cached?.Running == true;
        var locks = s.Config.LockNames ? s.Config.NameLocks : [];
        string? Why() => Refuse(name, ip, only, locks, x => Tailscale.Who(x).userId);
        if (Why() == null) return;
        // A device added a minute ago isn't in the list yet: ask Tailscale once more before turning anyone away.
        if (Tailscale.Installed) await Tailscale.StatusAsync(fresh: true);
        if (Why() is not { } why) return;
        for (var i = 0; i < 20; i++)
        {
            var reply = await s.SendAsync($"{(ServerTypes.AddonDir(s.Config) == "plugins" ? "minecraft:" : "")}kick {name} {why}");
            if (reply.Contains("Kicked")) { s.AppendLog([$"[HostPilot] Turned {name} away: {why}"]); return; }
            await Task.Delay(100); // the log line comes a moment before they're in
        }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Talks to the home router over UPnP: finds it with an SSDP search, reads its device description, and calls its
/// WAN service. Used read-only by the Tailscale check (the router's internet address), and to open or close a
/// server's ports when the host picks "Open ports on my router".
/// </summary>
public static class Upnp
{
    sealed record Router(Uri Control, string Type, IPAddress LocalIp);

    static async Task<Router?> FindAsync(CancellationToken ct)
    {
        using var udp = new UdpClient(0);
        var search = Encoding.ASCII.GetBytes(
            "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n");
        await udp.SendAsync(search, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
        var reply = Encoding.ASCII.GetString((await udp.ReceiveAsync(ct)).Buffer);
        var location = Regex.Match(reply, @"(?im)^location:\s*(\S+)").Groups[1].Value;
        // Only a router on the home network: never follow a description URL somewhere else.
        if (!Uri.TryCreate(location, UriKind.Absolute, out var loc) || !IPAddress.TryParse(loc.Host, out var routerIp)
            || !Tailscale.IsSharedOrPrivate(routerIp)) return null;

        var desc = await Http.Client.GetStringAsync(loc, ct);
        var svc = Regex.Match(desc, @"<serviceType>(urn:schemas-upnp-org:service:WAN(?:IP|PPP)Connection:\d)</serviceType>.*?<controlURL>([^<]+)</controlURL>", RegexOptions.Singleline);
        if (!svc.Success) return null;
        // This PC's address on the way to the router: where the router sends friends' traffic.
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Connect(routerIp, 1900);
        var local = ((IPEndPoint)probe.LocalEndPoint!).Address;
        return new Router(new Uri(loc, svc.Groups[2].Value), svc.Groups[1].Value, local);
    }

    sealed class RouterSilent(Exception why) : InvalidOperationException("The router stopped answering. Try again in a moment.", why);

    static async Task<string> CallAsync(Router r, string action, string args, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, r.Control)
        {
            Content = new StringContent(
                $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                $"<s:Body><u:{action} xmlns:u=\"{r.Type}\">{args}</u:{action}></s:Body></s:Envelope>", Encoding.UTF8, "text/xml"),
        };
        req.Headers.Add("SOAPAction", $"\"{r.Type}#{action}\"");
        HttpResponseMessage res;
        string body;
        try
        {
            res = await Http.Client.SendAsync(req, ct);
            body = await res.Content.ReadAsStringAsync(ct);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { throw new RouterSilent(e); }
        using var _ = res;
        if (!res.IsSuccessStatusCode)
        {
            var why = Regex.Match(body, @"<errorDescription>([^<]+)<").Groups[1].Value;
            throw new InvalidOperationException($"The router said no{(why.Length > 0 ? $" ({why})" : "")}.");
        }
        return body;
    }

    /// <summary>The router's own idea of its internet address; null when there's no UPnP router.</summary>
    public static async Task<string?> ExternalIpAsync()
    {
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            if (await FindAsync(wait.Token) is not { } r) return null;
            var body = await CallAsync(r, "GetExternalIPAddress", "", wait.Token);
            return Regex.Match(body, @"<NewExternalIPAddress>([^<]+)<").Groups[1].Value is { Length: > 0 } ip ? ip : null;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or HttpRequestException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Forwards each port to this PC (no expiry: they stay until closed here). Returns the router's internet address.</summary>
    public static async Task<string?> OpenAsync(IEnumerable<(int port, string proto)> ports, string label)
    {
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var r = await FindOrThrowAsync(wait.Token);
        var opened = new List<(int port, string proto)>();
        try
        {
            foreach (var (port, proto) in ports)
            {
                await CallAsync(r, "AddPortMapping",
                    $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>{proto.ToUpperInvariant()}</NewProtocol>" +
                    $"<NewInternalPort>{port}</NewInternalPort><NewInternalClient>{r.LocalIp}</NewInternalClient><NewEnabled>1</NewEnabled>" +
                    $"<NewPortMappingDescription>{System.Security.SecurityElement.Escape(label)}</NewPortMappingDescription><NewLeaseDuration>0</NewLeaseDuration>",
                    wait.Token);
                opened.Add((port, proto));
            }
        }
        catch (InvalidOperationException e)
        {
            // Half-open is worse than closed: nothing would record these, so nothing would ever close them.
            if (opened.Count > 0) try { await CloseAsync(opened); } catch (InvalidOperationException) { }
            if (e is not RouterSilent) throw;
            throw new InvalidOperationException("The router stopped answering while opening the ports. Try again, or use playit.gg instead.");
        }
        // The ports are open now, whether or not the router also tells its address.
        try
        {
            var body = await CallAsync(r, "GetExternalIPAddress", "", wait.Token);
            return Regex.Match(body, @"<NewExternalIPAddress>([^<]+)<").Groups[1].Value is { Length: > 0 } ip ? ip : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    public static async Task CloseAsync(IEnumerable<(int port, string proto)> ports)
    {
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var r = await FindOrThrowAsync(wait.Token);
        foreach (var (port, proto) in ports)
        {
            try
            {
                await CallAsync(r, "DeletePortMapping",
                    $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>{proto.ToUpperInvariant()}</NewProtocol>", wait.Token);
            }
            catch (InvalidOperationException e) when (e is not RouterSilent) { /* already gone (router restarted): that's what we wanted */ }
        }
    }

    static async Task<Router> FindOrThrowAsync(CancellationToken ct)
    {
        try
        {
            return await FindAsync(ct) ?? throw new InvalidOperationException("No router answered. Turn on UPnP in your router's settings, or use playit.gg instead.");
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or HttpRequestException)
        {
            throw new InvalidOperationException("No router answered. Turn on UPnP in your router's settings, or use playit.gg instead.");
        }
    }
}

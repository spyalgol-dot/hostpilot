using System.Net.Sockets;
using System.Text;

namespace HostPilot.Core;

/// <summary>
/// 7 Days to Die's console: a telnet port on 127.0.0.1 (no password, so the game opens it on localhost only).
/// One short connection per command, like RCON for Minecraft.
/// </summary>
public static class TelnetConsole
{
    public static async Task<string> SendAsync(int port, string command, CancellationToken ct = default)
    {
        if (command.Contains('\n') || command.Contains('\r')) throw new InvalidOperationException("One command per line.");
        using var tcp = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { await tcp.ConnectAsync("127.0.0.1", port, timeout.Token); }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            throw new InvalidOperationException("The server isn't ready for commands yet.");
        }
        var stream = tcp.GetStream();
        // The welcome text comes first; read past it so the reply below is the command's own.
        await ReadForAsync(stream, TimeSpan.FromMilliseconds(400), ct);
        try { await stream.WriteAsync(Encoding.UTF8.GetBytes(command + "\r\n"), ct); }
        catch (IOException) { throw new InvalidOperationException("The server isn't ready for commands yet."); }
        var reply = await ReadForAsync(stream, TimeSpan.FromMilliseconds(1200), ct);
        try { await stream.WriteAsync(Encoding.UTF8.GetBytes("exit\r\n"), ct); } catch (IOException) { }
        return reply.Trim();
    }

    /// <summary>Everything the server sends within the time given (telnet has no "end of reply").</summary>
    static async Task<string> ReadForAsync(NetworkStream stream, TimeSpan wait, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buf = new byte[4096];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(wait);
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buf, cts.Token)) > 0)
                text.Append(Encoding.UTF8.GetString(buf, 0, n).Where(c => c is '\n' or '\t' || (c >= ' ' && c != '\uFFFD')).ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (IOException) { }
        return text.ToString();
    }
}

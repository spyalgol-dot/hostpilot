using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace HostPilot.Core;

/// <summary>
/// Stands in for a sleeping server on its port. The server list shows "sleeping", and the first player who
/// tries to join wakes it (and is told to rejoin in a moment). Speaks just enough of the Minecraft protocol:
/// handshake, status, ping and the login disconnect message, all before compression or encryption start.
/// </summary>
public sealed class SleepListener : IDisposable
{
    readonly TcpListener _listener;
    readonly string _motd;
    readonly Func<Task> _wake;
    readonly CancellationTokenSource _cts = new();
    int _woken;

    public SleepListener(int port, string motd, Func<Task> wake)
    {
        _listener = new TcpListener(IPAddress.Any, port);
        _motd = motd;
        _wake = wake;
    }

    public void Start()
    {
        _listener.Start();
        _ = AcceptLoop();
    }

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) // someone hung up while knocking: the next one still has to be able to wake it
            {
                if (_cts.IsCancellationRequested) return;
                await Task.Delay(200);
                continue;
            }
            _ = Handle(client);
        }
    }

    async Task Handle(TcpClient client)
    {
        using var conn = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        try
        {
            var s = client.GetStream();
            var hs = await ReadPacket(s, ct);
            var pos = 0;
            if (ReadVarInt(hs, ref pos) != 0) return;
            var protocol = ReadVarInt(hs, ref pos);
            var addressLength = ReadVarInt(hs, ref pos); // "pos += ReadVarInt(ref pos)" would read pos before the call
            pos += addressLength;
            pos += 2; // port
            var next = ReadVarInt(hs, ref pos);
            if (next == 1)
            {
                await ReadPacket(s, ct); // status request
                var status = JsonSerializer.Serialize(new
                {
                    version = new { name = "Sleeping", protocol },
                    players = new { max = 0, online = 0 },
                    description = new { text = _motd },
                });
                await WritePacket(s, 0x00, String(status), ct);
                var ping = await ReadPacket(s, ct);
                if (ping.Length >= 9 && ping[0] == 0x01) await WritePacket(s, 0x01, ping[1..9], ct);
            }
            else
            {
                await ReadPacket(s, ct); // login start: anyone knocking wakes it
                var reason = JsonSerializer.Serialize(new { text = "The server was asleep and is starting now. Join again in about 30 seconds." });
                await WritePacket(s, 0x00, String(reason), ct);
                if (Interlocked.Exchange(ref _woken, 1) == 0) _ = Task.Run(_wake);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or IndexOutOfRangeException or ArgumentException) { }
    }

    internal static async Task<byte[]> ReadPacket(Stream s, CancellationToken ct)
    {
        var length = await ReadVarIntAsync(s, ct);
        if (length is < 1 or > 1 << 16) throw new IOException("Bad packet length.");
        var data = new byte[length];
        await s.ReadExactlyAsync(data, ct);
        return data;
    }

    internal static async Task WritePacket(Stream s, int id, byte[] body, CancellationToken ct)
    {
        var payload = VarInt(id).Concat(body).ToArray();
        await s.WriteAsync(VarInt(payload.Length).Concat(payload).ToArray(), ct);
    }

    static async Task<int> ReadVarIntAsync(Stream s, CancellationToken ct)
    {
        int value = 0, shift = 0;
        var b = new byte[1];
        while (true)
        {
            await s.ReadExactlyAsync(b, ct);
            value |= (b[0] & 0x7f) << shift;
            if ((b[0] & 0x80) == 0) return value;
            if ((shift += 7) > 28) throw new IOException("VarInt too long.");
        }
    }

    internal static int ReadVarInt(byte[] data, ref int pos)
    {
        int value = 0, shift = 0;
        while (true)
        {
            var b = data[pos++];
            value |= (b & 0x7f) << shift;
            if ((b & 0x80) == 0) return value;
            if ((shift += 7) > 28) throw new IOException("VarInt too long.");
        }
    }

    internal static byte[] VarInt(int value)
    {
        var bytes = new List<byte>();
        var v = (uint)value;
        do
        {
            var b = (byte)(v & 0x7f);
            v >>= 7;
            bytes.Add(v != 0 ? (byte)(b | 0x80) : b);
        } while (v != 0);
        return [.. bytes];
    }

    internal static byte[] String(string text)
    {
        var b = Encoding.UTF8.GetBytes(text);
        return [.. VarInt(b.Length), .. b];
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
    }
}

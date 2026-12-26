using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace HostPilot.Core;

/// <summary>
/// Minecraft RCON (Source RCON framing). The 26.x server reads ONE packet per socket read and closes
/// the connection on unknown packet types, so the common "dummy packet as end marker" trick kills it.
/// Instead: replies are split into 4096-char chunks sent back to back, so a shorter chunk is the last one;
/// after a full-size chunk, wait briefly for more.
/// </summary>
public sealed class RconClient : IDisposable
{
    const int TypeCommand = 2, TypeLogin = 3, ChunkChars = 4096;
    internal const int MaxRequestBytes = 1446; // vanilla closes the connection beyond this

    readonly TcpClient _tcp;
    readonly NetworkStream _stream;
    readonly SemaphoreSlim _lock = new(1, 1);
    int _nextId = 1;

    RconClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public static async Task<RconClient> ConnectAsync(string host, int port, string password, CancellationToken ct = default)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(host, port, timeout.Token);
            var c = new RconClient(tcp);
            await c.WriteAsync(1, TypeLogin, password, timeout.Token);
            var (id, _, _) = await c.ReadAsync(timeout.Token);
            if (id == -1) throw new InvalidOperationException("RCON password was rejected.");
            return c;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>How long a server may think about one command. Saving a huge world can take minutes; one that hangs never answers.</summary>
    internal static TimeSpan Patience = TimeSpan.FromMinutes(5);

    public async Task<string> CommandAsync(string command, CancellationToken ct = default)
    {
        using var hung = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hung.CancelAfter(Patience);
        try { return await AskAsync(command, hung.Token); }
        // Half a reply may be left in the line, so this connection is done.
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("The server doesn't answer."); }
    }

    async Task<string> AskAsync(string command, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var id = Interlocked.Increment(ref _nextId);
            await WriteAsync(id, TypeCommand, command, ct);
            var sb = new StringBuilder();
            while (true)
            {
                var (rid, _, body) = await ReadAsync(ct);
                if (rid != id) continue; // a late chunk of an earlier reply
                sb.Append(body);
                if (body.Length < ChunkChars || !await MoreWithinAsync(TimeSpan.FromMilliseconds(400), ct))
                    return sb.ToString();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    async Task<bool> MoreWithinAsync(TimeSpan wait, CancellationToken ct)
    {
        var until = DateTime.UtcNow + wait;
        while (_tcp.Available == 0)
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(10, ct);
        }
        return true;
    }

    async Task WriteAsync(int id, int type, string body, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        if (payload.Length > MaxRequestBytes)
            throw new InvalidOperationException($"Command too long for RCON ({payload.Length} bytes, max {MaxRequestBytes}).");
        var packet = new byte[4 + 4 + 4 + payload.Length + 2];
        BinaryPrimitives.WriteInt32LittleEndian(packet, packet.Length - 4);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), id);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8), type);
        payload.CopyTo(packet, 12);
        await _stream.WriteAsync(packet, ct);
    }

    async Task<(int id, int type, string body)> ReadAsync(CancellationToken ct)
    {
        var head = new byte[4];
        await _stream.ReadExactlyAsync(head, ct);
        var length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length < 10 || length > 1 << 20) throw new IOException($"Bad RCON packet length {length}.");
        var rest = new byte[length];
        await _stream.ReadExactlyAsync(rest, ct);
        var id = BinaryPrimitives.ReadInt32LittleEndian(rest);
        var type = BinaryPrimitives.ReadInt32LittleEndian(rest.AsSpan(4));
        var body = Encoding.UTF8.GetString(rest, 8, length - 10);
        return (id, type, body);
    }

    public void Dispose()
    {
        _stream.Dispose();
        _tcp.Dispose();
    }
}

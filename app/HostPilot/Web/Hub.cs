using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using HostPilot.Core;

namespace HostPilot;

/// <summary>Pushes live events to every open panel. Each client has its own bounded queue,
/// so one slow phone never holds up the others (oldest messages are dropped first).</summary>
public sealed class Hub
{
    readonly ConcurrentDictionary<Guid, Channel<byte[]>> _clients = new();
    static readonly JsonSerializerOptions Compact = new(JsonSerializerDefaults.Web); // Json.Opts indents (for files on disk)

    /// <summary>A panel is open somewhere, so live numbers are worth collecting.</summary>
    public bool Watched => !_clients.IsEmpty;

    public void Broadcast(object message)
    {
        if (_clients.IsEmpty) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Compact);
        foreach (var c in _clients.Values) c.Writer.TryWrite(bytes);
    }

    public async Task ServeAsync(WebSocket ws, object hello, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropOldest });
        _clients[id] = queue;
        queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(hello, Compact));
        var reader = Task.Run(async () =>
        {
            try
            {
                var buf = new byte[1024];
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buf, ct);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                }
            }
            finally { queue.Writer.TryComplete(); } // also when a phone just drops off: nobody collects messages for it any more
        });
        try
        {
            await foreach (var msg in queue.Reader.ReadAllAsync(ct))
                await ws.SendAsync(msg, WebSocketMessageType.Text, true, ct);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
        finally
        {
            _clients.TryRemove(id, out _);
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                try
                {
                    using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, soon.Token);
                }
                catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        }
        await reader.ContinueWith(_ => { });
    }
}

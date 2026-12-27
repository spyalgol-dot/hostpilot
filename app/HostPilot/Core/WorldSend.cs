using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Sends a server's world straight to a friend's HostPilot, with nothing in between: no account, no upload, no size limit.
/// The two PCs need one network they're both on (the same Wi-Fi, Tailscale, ZeroTier, Radmin). It takes three things:
/// <list type="bullet">
/// <item>the code, which says where this PC is and holds a one-time secret. It also names this PC's certificate, so the
/// friend knows it's really this PC and nobody on the way can read or change anything;</item>
/// <item>the host's yes to that friend, after seeing who asks;</item>
/// <item>the window staying open. Nothing listens before or after, and never on an address the internet can reach.</item>
/// </list>
/// On the wire, after TLS: the friend's hello, one line of JSON per answer, then the world's list, the hashes the friend
/// still needs, and those files one after another. A dropped connection goes on with the files that are still missing.
/// </summary>
public sealed class WorldSend : IDisposable
{
    internal sealed record Hello(string Secret, string Id, string Name);
    internal sealed record Answer(string State);
    /// <param name="A">Where this PC is, as ip:port. K: the secret. F: the certificate's SHA-256. The rest is only for showing.</param>
    internal sealed record CodeText(List<string> A, string K, string F, string N, string By, string M, string T, bool C, long S, int Mods);

    /// <summary>What the panel shows: "waiting", "asking", "sending", "dropped" or "sent".</summary>
    public sealed record View(string Code, string State, string? Who, string? From, long Done, long Total);

    const string CodeStart = "HPSEND1-";
    static readonly TimeSpan Answering = TimeSpan.FromMinutes(10), Forget = TimeSpan.FromHours(2);
    internal static TimeSpan Quiet = TimeSpan.FromSeconds(45), Beat = TimeSpan.FromSeconds(5);
    /// <summary>Tests only: both ends are this PC.</summary>
    internal static bool AllowThisPc;

    readonly ServerInstance _s;
    readonly IDisposable _hold;
    readonly SharedWorld.Version _world;
    readonly byte[] _list;
    readonly Dictionary<string, (string file, long size)> _files;
    readonly byte[] _secret = RandomNumberGenerator.GetBytes(16);
    readonly X509Certificate2 _cert;
    readonly List<TcpListener> _listeners = [];
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _room = new(8);
    readonly object _gate = new();
    string? _friend;      // the hello Id of whoever asks or was let in
    bool _allowed;
    int _turn;            // which connection may say how it's going: the friend's newest
    TaskCompletionSource<bool>? _ask;
    DateTime _last = DateTime.UtcNow, _shown;

    public View Now { get; private set; }

    WorldSend(ServerInstance s, IDisposable hold, SharedWorld.Version world, Dictionary<string, FileInfo> files, List<IPAddress> on)
    {
        (_s, _hold, _world, _cert) = (s, hold, world, NewCertificate());
        _list = JsonSerializer.SerializeToUtf8Bytes(world, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _files = world.Files.GroupBy(f => f.Value.Hash).ToDictionary(g => g.Key, g => (files[g.First().Key].FullName, g.First().Value.Size));
        foreach (var ip in on)
            try
            {
                var l = new TcpListener(ip, 0);
                l.Start(8);
                _listeners.Add(l);
            }
            catch (SocketException) { /* that network just went away: the others may do */ }
        if (_listeners.Count == 0) throw new InvalidOperationException("Windows didn't let HostPilot open a connection for your friend. Check that Tailscale (or the network you share) is on, then try again.");
        var code = new CodeText(_listeners.Select(l => l.LocalEndpoint.ToString()!).ToList(), Convert.ToBase64String(_secret), Convert.ToBase64String(SHA256.HashData(_cert.RawData)),
            s.Config.Name, world.By, world.Mc, world.Type, world.Cracked, world.Size, world.Mods.Count);
        Now = new View(CodeStart + Url(JsonSerializer.SerializeToUtf8Bytes(code)), "waiting", null, null, 0, 0);
    }

    static string Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static X509Certificate2 NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var made = new CertificateRequest("CN=HostPilot", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return new X509Certificate2(made.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable); // Windows can't serve a key that was never stored
    }

    // ---------- the sending side ----------

    /// <summary>Reads the world, then waits for a friend with the code. The server can't start until this is stopped.</summary>
    public static async Task StartAsync(ServerInstance s, string? myName, IProgress<string> log)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("Only Minecraft worlds can be sent for now.");
        if (!File.Exists(Path.Combine(s.WorldDir, "level.dat"))) throw new InvalidOperationException("This server has no world yet. Start it once, then send it.");
        var on = AllowThisPc ? [IPAddress.Loopback] : Connections.FriendAddresses();
        if (on.Count == 0) throw new InvalidOperationException("This PC isn't on a network with your friend yet. Turn on Tailscale, ZeroTier or Radmin VPN (Setup & extras), or join the same Wi-Fi.");
        var hold = s.Exclusive("sending this world to a friend");
        try
        {
            log.Report("Reading the world…");
            var files = await Task.Run(() => WorldFiles.Scan(s));
            var read = await Task.Run(() => WorldFiles.Read(files, null));
            var send = new WorldSend(s, hold, SharedWorld.Describe(s, read, SharedWorld.Remember(myName), ""), files, on);
            s.Sending = send;
            foreach (var l in send._listeners) _ = send.AcceptAsync(l);
            _ = send.ForgetAsync();
            s.Push();
        }
        catch
        {
            hold.Dispose();
            throw;
        }
        log.Report("Ready. Send your friend the code from the World page.");
    }

    /// <summary>A forgotten window doesn't keep the server from starting forever.</summary>
    async Task ForgetAsync()
    {
        try { while (DateTime.UtcNow - _last < Forget) await Task.Delay(TimeSpan.FromMinutes(1), _stop.Token); }
        catch (OperationCanceledException) { return; }
        Dispose();
    }

    void Show(string state, string? who = null, string? from = null, long done = 0, long total = 0)
    {
        lock (_gate)
        {
            _last = DateTime.UtcNow;
            Now = new View(Now.Code, state, who, from, done, total);
        }
        _s.Push();
    }

    async Task AcceptAsync(TcpListener l)
    {
        while (!_stop.IsCancellationRequested)
            try
            {
                var c = await l.AcceptTcpClientAsync(_stop.Token);
                if (!await _room.WaitAsync(0)) { c.Dispose(); continue; }
                _ = Task.Run(async () =>
                {
                    try { using (c) await ServeAsync(c); }
                    catch (Exception e) when (Dropped(e) || e is AuthenticationException or JsonException or InvalidOperationException) { }
                    finally { _room.Release(); }
                });
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { if (!_stop.IsCancellationRequested) await Task.Delay(500); }
    }

    /// <summary>The host's answer to whoever is asking.</summary>
    public void Decide(bool yes)
    {
        lock (_gate)
        {
            if (_ask == null) throw new InvalidOperationException("Nobody is asking any more.");
            _ask.TrySetResult(yes);
        }
    }

    async Task ServeAsync(TcpClient c)
    {
        c.NoDelay = true;
        await using var tls = new SslStream(c.GetStream());
        using (var t = Limit(TimeSpan.FromSeconds(15), _stop.Token))
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _cert }, t.Token);
        var hello = JsonSerializer.Deserialize<Hello>(await ReadBlockAsync(tls, 4096, _stop.Token));
        if (hello?.Secret == null || hello.Id == null || !Regex.IsMatch(hello.Id, "^[0-9a-f]{32}$")
            || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(hello.Secret), System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(_secret)))) return;
        var from = (c.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();
        var who = SharedWorld.Clean(hello.Name, 30) is { Length: > 0 } clean ? clean : "Someone";

        TaskCompletionSource<bool>? ask = null;
        lock (_gate)
        {
            if (_friend != hello.Id && Now.State == "dropped" && DateTime.UtcNow - _last > Answering) _friend = null; // isn't coming back
            if (_friend != hello.Id)
            {
                if (_friend == null)
                {
                    _friend = hello.Id;
                    _allowed = false;
                    ask = _ask = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            else if (!_allowed) ask = _ask ??= new(TaskCreationOptions.RunContinuationsAsynchronously); // came back while the host was still thinking
        }
        if (_friend != hello.Id)
        {
            await SayAsync(tls, "busy");
            return;
        }
        if (ask != null)
        {
            Show("asking", who, from);
            var until = DateTime.UtcNow + Answering;
            try
            {
                while (!ask.Task.IsCompleted && DateTime.UtcNow < until)
                {
                    await SayAsync(tls, "asking"); // also notices when the friend gave up
                    await Task.WhenAny(ask.Task, Task.Delay(Beat, _stop.Token));
                    _stop.Token.ThrowIfCancellationRequested();
                }
            }
            catch (Exception e) when (Dropped(e))
            {
                LetGo(hello.Id);
                throw;
            }
            if (!ask.Task.IsCompleted || !await ask.Task)
            {
                LetGo(hello.Id);
                await SayAsync(tls, "no");
                return;
            }
            lock (_gate) (_allowed, _ask) = (true, null);
        }

        await SayAsync(tls, "yes");
        var turn = Interlocked.Increment(ref _turn);
        long done = 0, total = 0;
        try
        {
            await WriteBlockAsync(tls, _list, _stop.Token);
            var want = JsonSerializer.Deserialize<List<string>>(await ReadBlockAsync(tls, SharedWorld.MaxList, _stop.Token, Answering)) ?? [];
            if (want.Any(h => h == null || !_files.ContainsKey(h))) throw new InvalidOperationException("asked for something that isn't in the world");
            total = want.Sum(h => _files[h].size);
            Show("sending", who, from, 0, total);
            var buffer = new byte[1 << 17];
            foreach (var h in want)
            {
                var (file, size) = _files[h];
                await using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
                for (var left = size; left > 0;)
                {
                    var n = await f.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), _stop.Token);
                    if (n == 0) throw new IOException("the file got shorter");
                    using (var t = Limit(Quiet, _stop.Token)) await tls.WriteAsync(buffer.AsMemory(0, n), t.Token);
                    left -= n;
                    done += n;
                    if (DateTime.UtcNow - _shown < TimeSpan.FromSeconds(1)) continue;
                    _shown = DateTime.UtcNow;
                    Show("sending", who, from, done, total);
                }
            }
            using (var t = Limit(Quiet, _stop.Token)) await tls.FlushAsync(t.Token);
            if (JsonSerializer.Deserialize<Answer>(await ReadBlockAsync(tls, 4096, _stop.Token, Answering))?.State != "done") throw new IOException("the friend didn't get everything");
        }
        catch (Exception e) when (!_stop.IsCancellationRequested && (Dropped(e) || e is JsonException or InvalidOperationException))
        {
            if (turn == _turn) Show("dropped", who, from, done, total); // the same friend may come back without asking again
            throw;
        }
        LetGo(hello.Id, tell: false);
        Show("sent", who, from, total, total); // the code stays good for the next friend, who asks again
    }

    void LetGo(string id, bool tell = true)
    {
        lock (_gate)
        {
            if (_friend != id) return;
            (_friend, _allowed, _ask) = (null, false, null);
        }
        if (tell && !_stop.IsCancellationRequested) Show("waiting");
    }

    /// <summary>The host is done, or changed their mind: the code stops working and the server can start again.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
        }
        foreach (var l in _listeners) l.Stop();
        if (_s.Sending == this) _s.Sending = null;
        _hold.Dispose();
        _s.Push();
    }

    // ---------- the wire ----------

    internal static bool Dropped(Exception e) => e is IOException or SocketException or OperationCanceledException or ObjectDisposedException;

    static CancellationTokenSource Limit(TimeSpan t, CancellationToken ct)
    {
        var c = CancellationTokenSource.CreateLinkedTokenSource(ct);
        c.CancelAfter(t);
        return c;
    }

    static Task SayAsync(Stream s, string state) => WriteBlockAsync(s, JsonSerializer.SerializeToUtf8Bytes(new Answer(state)), default);

    /// <summary>Four bytes of length, then that many bytes.</summary>
    static async Task WriteBlockAsync(Stream s, byte[] data, CancellationToken ct)
    {
        using var t = Limit(Quiet + TimeSpan.FromMinutes(data.Length >> 20), ct);
        await s.WriteAsync(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(data.Length)), t.Token);
        await s.WriteAsync(data, t.Token);
        await s.FlushAsync(t.Token);
    }

    static async Task<byte[]> ReadBlockAsync(Stream s, int max, CancellationToken ct, TimeSpan? wait = null)
    {
        var head = new byte[4];
        using (var t = Limit(wait ?? Quiet, ct)) await s.ReadExactlyAsync(head, t.Token);
        var length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(head));
        if (length < 0 || length > max) throw new IOException("Something else answered.");
        var all = new MemoryStream(); // grows with what really arrives, not with what the other side claims
        var buffer = new byte[Math.Min(length, 1 << 17)];
        while (all.Length < length)
        {
            using var t = Limit(Quiet, ct);
            var n = await s.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - all.Length)), t.Token);
            if (n == 0) throw new EndOfStreamException();
            all.Write(buffer, 0, n);
        }
        return all.ToArray();
    }

    // ---------- the receiving side ----------

    public static bool IsCode(string? code) => code?.Trim().StartsWith(CodeStart, StringComparison.Ordinal) == true;

    internal static CodeText ReadCode(string code)
    {
        var bad = new InvalidOperationException("That isn't a complete code. Copy all of it, from HPSEND1- to the end.");
        var t = Regex.Replace(code, @"\s", "");
        if (!t.StartsWith(CodeStart) || t.Length > 4000) throw bad;
        t = t[CodeStart.Length..].Replace('-', '+').Replace('_', '/');
        try
        {
            var c = JsonSerializer.Deserialize<CodeText>(Convert.FromBase64String(t.PadRight((t.Length + 3) / 4 * 4, '=')));
            return c is { A.Count: > 0 and <= 16, K: not null, F: not null, M: not null, T: not null } && Convert.FromBase64String(c.F).Length == 32 && ServerTypes.Find(c.T) != null ? c : throw bad;
        }
        catch (Exception e) when (e is FormatException or JsonException) { throw bad; }
    }

    /// <summary>What a code says about the world, before anything is asked or downloaded.</summary>
    public static SharedWorld.Found Look(string code)
    {
        var c = ReadCode(code);
        return new(null, code.Trim(), Named(c.N), SharedWorld.Clean(c.By, 30) is { Length: > 0 } by ? by : "Someone", DateTime.UtcNow, SharedWorld.Clean(c.M, 30), c.T, c.C, Math.Max(0, c.S), Math.Max(0, c.Mods), Copy: true);
    }

    static string Named(string? n) => SharedWorld.Clean(n, 60) is { Length: > 0 } clean ? clean : "A friend's world";
    static string Receiving => Path.Combine(Paths.Root, "receiving");

    /// <summary>Gets the world a friend sends into a new server of the same kind. The copy is this PC's own from then on.</summary>
    public static async Task<string> ReceiveAsync(ServerManager mgr, SharedWorld.JoinRequest r, IProgress<string> log)
    {
        var code = ReadCode(r.Code!);
        if (code.C && !r.AllowCracked) throw new InvalidOperationException("This world's server lets TLauncher players in without a Minecraft account. Tick the box to say that's fine.");
        if (!r.AcceptEula) throw new InvalidOperationException("Accept the Minecraft EULA first.");
        var dir = Path.Combine(Receiving, Convert.ToHexString(Convert.FromBase64String(code.F))[..24].ToLowerInvariant());
        var world = await DownloadAsync(code, SharedWorld.Remember(r.MyName), dir, log);
        if (world.Cracked && !r.AllowCracked) throw new InvalidOperationException("This world's server lets TLauncher players in without a Minecraft account, and the code didn't say so. Nothing was made.");

        var made = await Creator.CreateMinecraftAsync(new CreateRequest(Named(code.N), world.Mc, r.RamMb, r.Port, world.Cracked, true, Optimize: false, world.Type), log);
        var s = mgr.Add(made);
        log.Report("Putting the world in place…");
        await Task.Run(() => Place(s, world, dir));
        var gone = await Mods.InstallExactAsync(s, world.Mods.Select(m => m.Sha1).ToList(), log);
        if (gone.Count > 0) log.Report($"Not on Modrinth, so ask your friend for the file and add it on the Mods page before you start: {string.Join(", ", world.Mods.Where(m => gone.Contains(m.Sha1)).Select(m => m.Name))}.");
        s.Push();
        log.Report("Ready. This copy is yours: what you build here stays on this PC.");
        return s.Id;
    }

    internal static void Place(ServerInstance s, SharedWorld.Version world, string dir)
    {
        using (s.Exclusive("getting the world"))
        {
            WorldFiles.Swap(s, world.Files, WorldFiles.Read(WorldFiles.Scan(s), null), dir);
            SharedWorld.UseSettings(s, world);
        }
        Directory.Delete(dir, true);
    }

    /// <summary>
    /// Asks, waits for the friend's yes and downloads into dir until every file is there and matches its checksum. What
    /// arrived stays, so after a drop (or a new try with the same code) only the rest is sent.
    /// </summary>
    internal static async Task<SharedWorld.Version> DownloadAsync(CodeText code, string myName, string dir, IProgress<string> log, TimeSpan? retryFor = null)
    {
        if (Directory.Exists(Receiving)) // half a world nobody came back for
            foreach (var old in Directory.GetDirectories(Receiving).Where(d => d != dir && Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-3))) Directory.Delete(old, true);
        Directory.CreateDirectory(dir);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var (moved, tries) = (DateTime.UtcNow, 0);
        while (true)
            try { return await OnceAsync(code, new Hello(code.K, id, myName), dir, log, () => (moved, tries) = (DateTime.UtcNow, 1)); }
            catch (Exception e) when (Dropped(e) || e is AuthenticationException)
            {
                if (tries == 0 || DateTime.UtcNow - moved > (retryFor ?? TimeSpan.FromMinutes(10))) // never got through, or not any more
                    throw new InvalidOperationException(tries == 0
                        ? $"Can't reach {Whose(code)} PC. You both need to be on the same network: Tailscale (with that PC shared to you), ZeroTier, Radmin VPN or the same Wi-Fi. Ask them to keep the World page's sending window open, and to press Allow if Windows asks about HostPilot."
                        : $"The connection to {Whose(code)} PC dropped and didn't come back. Press Get it with the same code to go on where it stopped.");
                if (tries++ == 1) log.Report("The connection dropped. Trying again…");
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, tries)));
            }
    }

    static string Whose(CodeText c) => SharedWorld.Clean(c.By, 30) is { Length: > 0 } n ? $"{n}'s" : "your friend's";

    static async Task<SslStream> ConnectAsync(CodeText code)
    {
        // Only ever a PC on a network of friends: a code can't make HostPilot call an address on the internet.
        var to = code.A.Select(a => IPEndPoint.TryParse(a ?? "", out var p) && (AllowThisPc || Connections.IsFriendAddress(p.Address)) ? p : null).OfType<IPEndPoint>().ToList();
        if (to.Count == 0) throw new InvalidOperationException("That code doesn't lead to a PC on a network you share.");
        using var give = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var tries = to.Select(async p =>
        {
            var c = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            SslStream? tls = null;
            try
            {
                await c.ConnectAsync(p, give.Token);
                tls = new SslStream(c.GetStream(), false, (_, cert, _, _) => cert != null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.GetRawCertData()), Convert.FromBase64String(code.F)));
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "HostPilot" }, give.Token);
                return tls;
            }
            catch
            {
                if (tls != null) await tls.DisposeAsync();
                c.Dispose();
                throw;
            }
        }).ToList();
        SslStream? first = null;
        Exception? why = null;
        while (tries.Count > 0)
        {
            var t = await Task.WhenAny(tries);
            tries.Remove(t);
            if (t.IsCompletedSuccessfully)
            {
                if (first == null)
                {
                    first = t.Result;
                    give.Cancel();
                }
                else await t.Result.DisposeAsync();
            }
            else why = t.Exception?.InnerException;
        }
        return first ?? throw new IOException("No answer.", why);
    }

    static async Task<SharedWorld.Version> OnceAsync(CodeText code, Hello hello, string dir, IProgress<string> log, Action moved)
    {
        await using var tls = await ConnectAsync(code);
        await WriteBlockAsync(tls, JsonSerializer.SerializeToUtf8Bytes(hello), default);
        for (var told = false; ;)
        {
            var state = JsonSerializer.Deserialize<Answer>(await ReadBlockAsync(tls, 4096, default))?.State;
            moved();
            if (state == "yes") break;
            if (state == "busy") throw new InvalidOperationException($"{Whose(code)} PC is busy with someone else. Try again when that's done.");
            if (state != "asking") throw new InvalidOperationException("Your friend said no, or didn't answer.");
            if (!told) log.Report($"Connected. Waiting for a yes on {Whose(code)} PC…");
            told = true;
        }
        SharedWorld.Version world;
        try
        {
            var list = await ReadBlockAsync(tls, SharedWorld.MaxList, default);
            world = SharedWorld.ParseVersion(list, JsonDocument.Parse(list).RootElement.GetProperty("id").GetString() ?? "");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException) { throw new InvalidOperationException("That PC sent a list HostPilot can't read. Nothing was changed."); }
        if (world.Mc != code.M || world.Type != code.T) throw new InvalidOperationException("That PC sent another world than the code names. Nothing was changed.");

        var want = world.Files.Values.DistinctBy(f => f.Hash).Where(f => !File.Exists(Path.Combine(dir, f.Hash))).ToList();
        var total = want.Sum(f => f.Size);
        var room = new DriveInfo(Path.GetFullPath(dir)).AvailableFreeSpace;
        if (room < total + world.Size + (1L << 30)) // the files, then the world made of them, then Minecraft
            throw new InvalidOperationException($"This PC's drive has {room >> 30} GB free, and getting this world needs about {(total + world.Size >> 30) + 2} GB.");
        await WriteBlockAsync(tls, JsonSerializer.SerializeToUtf8Bytes(want.Select(f => f.Hash)), default);
        long done = 0;
        var said = DateTime.UtcNow;
        log.Report($"Getting {want.Count} files, {Math.Max(1, total >> 20)} MB…");
        var buffer = new byte[1 << 17];
        foreach (var f in want)
        {
            var part = Path.Combine(dir, f.Hash + ".part");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                for (var left = f.Size; left > 0;)
                {
                    int n;
                    using (var t = Limit(Quiet, default)) n = await tls.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), t.Token);
                    if (n == 0) throw new EndOfStreamException();
                    sha.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n));
                    left -= n;
                    done += n;
                    moved();
                    if (DateTime.UtcNow - said < TimeSpan.FromSeconds(5)) continue;
                    said = DateTime.UtcNow;
                    log.Report($"{done >> 20} of {Math.Max(1, total >> 20)} MB");
                }
            if (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() != f.Hash)
            {
                File.Delete(part);
                throw new InvalidOperationException("A file arrived different from what your friend's PC listed, so nothing was changed. Ask them to stop sending, start again and give you the new code.");
            }
            File.Move(part, Path.Combine(dir, f.Hash), true);
        }
        await SayAsync(tls, "done");
        return world;
    }
}

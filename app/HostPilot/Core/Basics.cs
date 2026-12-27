using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>Where HostPilot keeps everything. HOSTPILOT_HOME overrides it (tests, throwaway runs).</summary>
public static class Paths
{
    public static readonly string Root = Environment.GetEnvironmentVariable("HOSTPILOT_HOME") is { Length: > 0 } home
        ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HostPilot");

    public static string Servers => Dir("servers");
    public static string Backups => Dir("backups");
    public static string Java => Dir("java");
    public static string Cache => Dir("cache");
    /// <summary>SteamCMD, which downloads and updates the non-Minecraft game servers.</summary>
    public static string SteamCmd => Dir("steamcmd");

    static string Dir(string name)
    {
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A new, unused folder under servers/ named after the server.</summary>
    public static string NewServerDir(string name)
    {
        var slug = Regex.Replace(name.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        // Short: Windows allows 260 letters for a whole path, and mods bring long ones.
        if (slug.Length > 40) slug = slug[..40].Trim('-');
        if (slug.Length == 0) slug = "server";
        // Names Windows keeps for itself: no folder can be called "con".
        if (Regex.IsMatch(slug, "^(con|prn|aux|nul|com[0-9]|lpt[0-9])$")) slug = "server-" + slug;
        lock (NewDir) // two at once would be given the same one
        {
            var dir = Path.Combine(Servers, slug);
            for (var i = 2; Directory.Exists(dir) || File.Exists(dir); i++) dir = Path.Combine(Servers, $"{slug}-{i}");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    static readonly object NewDir = new();
}

public static class Json
{
    public static readonly JsonSerializerOptions Opts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>default when the file is missing or empty (an empty file holds nothing to lose; reading it as JSON throws).</summary>
    public static T? Read<T>(string path) =>
        File.Exists(path) && File.ReadAllText(path) is { } text && !string.IsNullOrWhiteSpace(text)
            ? JsonSerializer.Deserialize<T>(text, Opts)
            : default;

    /// <summary>
    /// Like Read, but a file that isn't valid JSON (edited by hand, or damaged) is set aside as name.broken and default
    /// comes back, so one bad file can't stop HostPilot from opening. For files HostPilot can rebuild with defaults.
    /// </summary>
    public static T? ReadOrSetAside<T>(string path)
    {
        try { return Read<T>(path); }
        catch (JsonException)
        {
            File.Move(path, path + ".broken", true);
            return default;
        }
    }

    /// <summary>The text as JSON, or null when it's empty or not valid JSON (an error page, a cut-off file).</summary>
    public static System.Text.Json.Nodes.JsonNode? ParseOrNull(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return System.Text.Json.Nodes.JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    /// <summary>The file as JSON, or null when it's missing, empty or not valid JSON.</summary>
    public static System.Text.Json.Nodes.JsonNode? ReadNode(string path) =>
        File.Exists(path) ? ParseOrNull(File.ReadAllText(path)) : null;

    /// <summary>Write via a temp file so a crash never leaves half a file behind.</summary>
    public static void Write(string path, object value) => Files.WriteAtomic(path, JsonSerializer.Serialize(value, Opts));
}

public static class Files
{
    /// <summary>The drive a path is on: "D:\\" on Windows, where the disk is mounted on Linux.</summary>
    public static string? DriveOf(string path)
    {
        path = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(path);
        return DriveInfo.GetDrives().Select(d => d.Name).Where(n => n == "/" || path == n || path.StartsWith(n + "/", StringComparison.Ordinal)).MaxBy(n => n.Length);
    }

    static readonly object[] Writing = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();

    /// <summary>The new text or the old one, never half of it: also when the power goes out, or two parts of HostPilot save the same file.</summary>
    public static void WriteAtomic(string path, string text) => WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(text));

    public static void WriteAtomic(string path, byte[] bytes)
    {
        path = Path.GetFullPath(path);
        var tmp = path + ".tmp";
        lock (Writing[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Writing.Length])
        {
            // First run on a fresh PC: %LOCALAPPDATA%\HostPilot doesn't exist yet.
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var f = File.Create(tmp))
            {
                f.Write(bytes);
                f.Flush(true); // on the disk before it takes the old one's place
            }
            MoveOver(tmp, path);
        }
    }

    /// <summary>Puts a finished file in place. Virus scanners and search like to hold a file for a moment, so that gets a few more tries.</summary>
    public static void MoveOver(string from, string to)
    {
        for (var tries = 1; ; tries++)
            try { File.Move(from, to, true); return; }
            catch (Exception e) when (tries < 12 && (e is UnauthorizedAccessException || e is IOException and not (FileNotFoundException or DirectoryNotFoundException))) { Thread.Sleep(20 * tries); }
    }

    /// <summary>Moves a file or a whole folder to a name that's free. A folder can't move while a scanner has one file in it open, so this waits a little too.</summary>
    public static void Move(string from, string to)
    {
        for (var tries = 1; ; tries++)
            try { Directory.Move(from, to); return; } // moves a file too
            catch (Exception e) when (tries < 12 && (e is UnauthorizedAccessException or IOException) && Path.Exists(from) && !Path.Exists(to)) { Thread.Sleep(20 * tries); }
    }

    /// <summary>Clears a work folder of ours. What a scanner still holds stays behind until the next time: tidying up never makes finished work fail.</summary>
    public static bool TryDeleteFolder(string dir)
    {
        for (var tries = 1; ; tries++)
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (tries == 4) return false; Thread.Sleep(30 * tries); }
    }

    /// <summary>True while a running Minecraft server holds the world's session.lock.</summary>
    public static bool IsLocked(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
    }

    public static string RandomToken(int bytes = 24) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).Replace('+', 'a').Replace('/', 'b').TrimEnd('=');
}

public static class Net
{
    public static bool PortFree(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Any, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }

    /// <summary>For games that use UDP (Valheim, Palworld…): true if nothing is bound to the UDP port.</summary>
    public static bool UdpPortFree(int port)
    {
        try
        {
            using var u = new UdpClient(new IPEndPoint(IPAddress.Any, port));
            return true;
        }
        catch (SocketException) { return false; }
    }

    public static int FreePort(int from, ISet<int>? taken = null)
    {
        for (var p = from; p < from + 1000; p++)
            if (taken?.Contains(p) != true && PortFree(p)) return p;
        throw new InvalidOperationException($"No free port found from {from}.");
    }
}

public static class Http
{
    public static readonly HttpClient Client = Create();

    static HttpClient Create()
    {
        var c = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        }) { Timeout = TimeSpan.FromMinutes(15) };
        // Modrinth and Mojang ask for a UA that names the app.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("HostPilot/0.1 (github.com/spyalgol-dot/hostpilot)");
        return c;
    }

    /// <summary>A reply that's empty or not JSON (an outage page, a proxy) says which site sent it,
    /// instead of "The input does not contain any JSON tokens".</summary>
    public static async Task<T?> GetJsonAsync<T>(string url, CancellationToken ct = default)
    {
        var text = await Client.GetStringAsync(url, ct);
        var site = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException($"{site} sent back an empty reply. Try again in a minute.");
        try { return JsonSerializer.Deserialize<T>(text, Json.Opts); }
        catch (JsonException) { throw new InvalidOperationException($"{site} sent back something that isn't the data HostPilot expected. Try again in a minute."); }
    }

    /// <summary>The kind of checksum, told by its length: each site publishes its own (Mojang sha1, Paper sha256, Purpur md5).</summary>
    internal static HashAlgorithmName ChecksumKind(string? checksum) => checksum?.Length switch
    {
        32 => HashAlgorithmName.MD5,
        64 => HashAlgorithmName.SHA256,
        128 => HashAlgorithmName.SHA512,
        _ => HashAlgorithmName.SHA1,
    };

    /// <summary>Download to dest (via a temp file), checking the checksum (md5, sha1, sha256 or sha512) when given and stopping past <paramref name="max"/> bytes.</summary>
    public static async Task DownloadAsync(string url, string dest, string? checksum = null,
        IProgress<string>? log = null, CancellationToken ct = default, Action<HttpRequestMessage>? configure = null, long max = long.MaxValue)
    {
        // Two jobs can want the same file at once (a shared cache): the second waits, then puts its own copy in place.
        var gate = Downloading.GetOrAdd(Path.GetFullPath(dest).ToLowerInvariant(), _ => new(1, 1));
        await gate.WaitAsync(ct);
        try { await DownloadOneAsync(url, dest, checksum, log, ct, configure, max); }
        finally { gate.Release(); }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Downloading = new();

    /// <summary>How long a download may send nothing at all before it's given up.</summary>
    internal static TimeSpan Quiet = TimeSpan.FromSeconds(90);

    /// <summary>Hands on what arrives, piece by piece. A line that went dead without saying so ends in an error instead of waiting forever.</summary>
    internal static async Task ReadAllAsync(Stream from, int piece, Func<ReadOnlyMemory<byte>, ValueTask> use, CancellationToken ct, TimeSpan? quiet = null)
    {
        var buf = new byte[piece];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            limit.CancelAfter(quiet ?? Quiet);
            int n;
            try { n = await from.ReadAsync(buf, limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("The download stopped halfway. Check the internet connection, then try again."); }
            limit.CancelAfter(Timeout.InfiniteTimeSpan);
            if (n == 0) return;
            await use(buf.AsMemory(0, n));
        }
    }

    static async Task DownloadOneAsync(string url, string dest, string? checksum, IProgress<string>? log, CancellationToken ct, Action<HttpRequestMessage>? configure, long max)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        configure?.Invoke(req);
        using var res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength;
        var tmp = dest + ".part";
        using var hash = IncrementalHash.CreateHash(ChecksumKind(checksum));
        await using (var src = await res.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(tmp))
        {
            long done = 0, lastReport = 0;
            await ReadAllAsync(src, 81920, async got =>
            {
                await dst.WriteAsync(got, ct);
                hash.AppendData(got.Span);
                done += got.Length;
                if (done > max) throw new InvalidOperationException($"{Path.GetFileName(dest)} is bigger than expected, so the download was stopped.");
                if (total > 0 && done - lastReport > total / 10)
                {
                    lastReport = done;
                    log?.Report($"  {done * 100 / total}%");
                }
            }, ct);
        }
        var got = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (checksum != null && !string.Equals(got, checksum, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(tmp);
            throw new InvalidOperationException($"Download of {Path.GetFileName(dest)} was corrupted (checksum mismatch).");
        }
        for (var tries = 0; ; tries++)
        {
            // Virus scanners like to hold a new file for a moment.
            try { File.Move(tmp, dest, true); return; }
            catch (Exception e) when (tries < 10 && (e is IOException or UnauthorizedAccessException)) { await Task.Delay(300, ct); }
        }
    }
}

/// <summary>Progress lines passed on at once and in order. .NET's own Progress hands each to another thread, where they can overtake each other.</summary>
public sealed class Lines(Action<string> to) : IProgress<string>
{
    public void Report(string value) => to(value);
}

/// <summary>
/// Numbers and dates the same on every PC. A German Windows writes 1,5, and some count years or write digits their own
/// way: none of that may end up in a server's settings, a command or a file name. The panel shows people their own way.
/// </summary>
public static class PlainNumbers
{
    public static void Use() => System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentCulture =
        System.Globalization.CultureInfo.InvariantCulture;
}

public static class SystemInfo
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    /// <summary>MB of RAM total/free, and free commit (what Java heaps actually need on Windows).</summary>
    public static (long totalMb, long freeMb, long freeCommitMb) Memory()
    {
        if (!OperatingSystem.IsWindows()) return LinuxMemory();
        var s = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        GlobalMemoryStatusEx(ref s);
        return ((long)(s.TotalPhys >> 20), (long)(s.AvailPhys >> 20), (long)(s.AvailPageFile >> 20));
    }

    /// <summary>Linux: what the kernel says is free for a program, caches included.</summary>
    static (long totalMb, long freeMb, long freeCommitMb) LinuxMemory()
    {
        long total = 0, free = 0, swap = 0;
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                long Mb() => long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) >> 10;
                if (line.StartsWith("MemTotal:")) total = Mb();
                else if (line.StartsWith("MemAvailable:")) free = Mb();
                else if (line.StartsWith("SwapFree:")) swap = Mb();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { }
        return (total, free, free + swap);
    }

    /// <summary>Linux: idle and total time of all cores since it started (the first line of /proc/stat).</summary>
    static bool LinuxTimes(out long idle, out long total)
    {
        idle = total = 0;
        try
        {
            var n = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(long.Parse).ToArray();
            (idle, total) = (n[3] + n[4], n.Sum());
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException or InvalidOperationException) { return false; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    static long _idle, _total;
    static double? _cpu;

    /// <summary>Called every 2 seconds: how busy the whole PC is, smoothed over about 10 seconds so one blip isn't "busy".</summary>
    public static void SampleCpu()
    {
        long idle, total;
        if (OperatingSystem.IsWindows())
        {
            if (!GetSystemTimes(out idle, out var kernel, out var user)) return;
            total = kernel + user; // kernel time includes idle time
        }
        else if (!LinuxTimes(out idle, out total)) return;
        if (_total != 0 && total > _total)
        {
            var now = CpuPercent(idle - _idle, total - _total);
            _cpu = _cpu is { } was ? was * 0.8 + now * 0.2 : now;
        }
        (_idle, _total) = (idle, total);
    }

    internal static double CpuPercent(long idle, long total) => Math.Clamp(100.0 * (total - idle) / total, 0, 100);

    /// <summary>How busy the PC is (percent, null until measured) and its free memory (MB, null when unknown).</summary>
    public static (double? cpu, long? freeMb) Load()
    {
        var (total, free, _) = Memory();
        return (_cpu, total > 0 ? free : null);
    }
}

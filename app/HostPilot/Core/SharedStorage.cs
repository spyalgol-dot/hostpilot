using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace HostPilot.Core;

/// <summary>
/// A place a group keeps a shared world in (see <see cref="SharedWorld"/>): named files, nothing more. Two kinds exist: a
/// folder other PCs see too, and a storage bucket. Another kind (say, storage run for HostPilot's users) only has to do this.
/// What's in there was written by other people's PCs, so nothing read from it is trusted.
/// </summary>
public interface ISharedStorage
{
    /// <summary>Shown to the host.</summary>
    string Where { get; }
    /// <summary>True when another program (Google Drive, OneDrive…) still has to upload what's written here.</summary>
    bool Synced { get; }

    sealed record Item(string Key, long Size, TimeSpan Age);

    Task<List<Item>> ListAsync(string prefix, CancellationToken ct = default);
    /// <summary>The file, or null when it isn't there. Refuses one bigger than max.</summary>
    Task<byte[]?> ReadAsync(string key, int max, CancellationToken ct = default);
    Task WriteAsync(string key, byte[] data, CancellationToken ct = default);
    /// <summary>Sends a file from this PC; it only counts once every byte arrived.</summary>
    Task UploadAsync(string key, string file, string sha256, CancellationToken ct = default);
    /// <summary>Fetches to a file on this PC and checks its size and SHA-256. False when it isn't there.</summary>
    Task<bool> DownloadAsync(string key, string file, string sha256, long size, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
}

internal static class StorageFiles
{
    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string Hash(string file)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    const string Damaged = "A file of the shared world is damaged or not completely uploaded yet. Nothing on this PC was changed; try again in a few minutes.";

    /// <summary>Copies from a stream nobody vouches for: stops at the size it should have, and keeps it only if the hash is right.</summary>
    public static async Task SaveCheckedAsync(Stream from, string file, string sha256, long size, CancellationToken ct)
    {
        var part = file + ".part";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        try
        {
            await using (var to = File.Create(part))
            {
                await Http.ReadAllAsync(from, 1 << 17, async got =>
                {
                    if ((done += got.Length) > size) throw new IOException(Damaged);
                    hash.AppendData(got.Span);
                    await to.WriteAsync(got, ct);
                }, ct);
            }
            if (done != size || Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() != sha256) throw new IOException(Damaged);
        }
        catch
        {
            // Half a file is no use to anyone, and it can be gigabytes.
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        Files.MoveOver(part, file);
    }
}

/// <summary>A folder other PCs see too: Google Drive, OneDrive or Dropbox's folder, Syncthing, or a network folder.</summary>
public sealed class FolderStorage(string root, bool synced) : ISharedStorage
{
    public string Where => root;
    public bool Synced => synced;

    string At(string key) => Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A folder that's gone (an unplugged drive, a signed-out Google Drive) must never look like an empty one.</summary>
    void Check()
    {
        if (!Directory.Exists(root)) throw new IOException($"{root} isn't there right now. Plug the drive in, or open the app that syncs it.");
    }

    public Task<List<ISharedStorage.Item>> ListAsync(string prefix, CancellationToken ct = default) => Task.Run(() =>
    {
        Check();
        var dir = new DirectoryInfo(At(prefix));
        if (!dir.Exists) return [];
        return dir.EnumerateFiles("*", SearchOption.AllDirectories).Where(f => !f.Name.EndsWith(".part"))
            .Select(f => new ISharedStorage.Item(Path.GetRelativePath(root, f.FullName).Replace('\\', '/'), f.Length, DateTime.UtcNow - f.LastWriteTimeUtc)).ToList();
    }, ct);

    public async Task<byte[]?> ReadAsync(string key, int max, CancellationToken ct = default)
    {
        Check();
        var f = new FileInfo(At(key));
        if (!f.Exists) return null;
        if (f.Length > max) throw new IOException("The shared world has a file that's far bigger than it should be.");
        for (var tries = 1; ; tries++)
            try
            {
                // Shared, so another PC's HostPilot on this same folder can put a newer one in place meanwhile.
                await using var from = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var all = new MemoryStream();
                await from.CopyToAsync(all, ct);
                return all.Length <= max ? all.ToArray() : throw new InvalidDataException();
            }
            catch (InvalidDataException) { throw new IOException("The shared world has a file that's far bigger than it should be."); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; } // taken away since
            catch (Exception e) when (tries < 6 && (e is IOException or UnauthorizedAccessException)) { await Task.Delay(50 * tries, ct); }
    }

    public Task WriteAsync(string key, byte[] data, CancellationToken ct = default) =>
        PutAsync(key, part => File.WriteAllBytesAsync(part, data, ct), StorageFiles.Hash(data), ct);

    public Task UploadAsync(string key, string file, string sha256, CancellationToken ct = default) =>
        PutAsync(key, part => Task.Run(() =>
        {
            File.Copy(file, part, true);
            File.SetLastWriteTimeUtc(part, DateTime.UtcNow); // its age here is since it was sent, not since it was last played
        }, ct), sha256, ct);

    /// <summary>Written under another name, read back, then renamed: nobody ever sees half a file under its real name.</summary>
    async Task PutAsync(string key, Func<string, Task> write, string sha256, CancellationToken ct)
    {
        Check();
        var to = At(key);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        for (var attempt = 1; ; attempt++)
            try
            {
                await write(to + ".part");
                if (StorageFiles.Hash(to + ".part") != sha256) throw new IOException("A file didn't arrive whole in the shared folder.");
                Files.MoveOver(to + ".part", to);
                return;
            }
            // The sync app has the file open for a moment.
            catch (Exception e) when (attempt < 4 && (e is IOException or UnauthorizedAccessException)) { await Task.Delay(500 * attempt, ct); }
    }

    public async Task<bool> DownloadAsync(string key, string file, string sha256, long size, CancellationToken ct = default)
    {
        Check();
        if (!File.Exists(At(key))) return false;
        await using var from = new FileStream(At(key), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await StorageFiles.SaveCheckedAsync(from, file, sha256, size, ct);
        return true;
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        Check();
        for (var tries = 1; File.Exists(At(key)); tries++)
            try { File.Delete(At(key)); return; }
            catch (Exception e) when (tries < 6 && (e is IOException or UnauthorizedAccessException)) { await Task.Delay(50 * tries, ct); }
    }
}

/// <summary>
/// A storage bucket that speaks Amazon's S3 language: Cloudflare R2 and Backblaze B2 both do, and both have free space.
/// Requests are signed as Amazon describes (Signature Version 4), and carry the content's SHA-256, so the storage itself
/// refuses a file that changed on the way.
/// </summary>
public sealed partial class BucketStorage : ISharedStorage
{
    public sealed record Keys(string Endpoint, string Bucket, string KeyId, string Secret, string Prefix);

    /// <summary>Tests run a pretend bucket on this PC.</summary>
    internal static bool AllowThisPc { get; set; }

    static readonly HttpClient Client = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
        { Timeout = TimeSpan.FromMinutes(20) };

    readonly Keys _k;
    readonly Uri _endpoint;

    public BucketStorage(Keys k)
    {
        _endpoint = CleanEndpoint(k.Endpoint, k.Bucket);
        if (!BucketName().IsMatch(k.Bucket)) throw new InvalidOperationException("Bucket names have only small letters, digits, dots and dashes.");
        if (string.IsNullOrWhiteSpace(k.KeyId) || string.IsNullOrWhiteSpace(k.Secret)) throw new InvalidOperationException("Paste both parts of the key: the key ID and the secret.");
        if (!PrefixName().IsMatch(k.Prefix)) throw new InvalidOperationException("That isn't a shared world's name in the bucket.");
        _k = k with { KeyId = k.KeyId.Trim(), Secret = k.Secret.Trim() };
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$")] private static partial Regex BucketName();
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,80}$")] private static partial Regex PrefixName();

    /// <summary>What R2 and B2 show as the endpoint, with or without https:// and with or without the bucket at the end.</summary>
    internal static Uri CleanEndpoint(string endpoint, string bucket)
    {
        var text = (endpoint ?? "").Trim();
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Host.Length == 0 || u.UserInfo.Length > 0
            || (u.Scheme != "https" && !(AllowThisPc && u.IsLoopback)) || (u.AbsolutePath.Trim('/') is { Length: > 0 } path && path != bucket))
            throw new InvalidOperationException("Paste the endpoint your storage shows, like https://1234abcd.r2.cloudflarestorage.com or s3.us-west-004.backblazeb2.com.");
        return new Uri(u.GetLeftPart(UriPartial.Authority));
    }

    /// <summary>The region is part of the signature. R2 calls it "auto"; B2 and Amazon have it in the address (s3.us-west-004.backblazeb2.com).</summary>
    internal static string Region(string host) =>
        host.EndsWith(".r2.cloudflarestorage.com", StringComparison.OrdinalIgnoreCase) ? "auto"
        : Regex.Match(host, @"^s3[.-]([a-z0-9-]+)\.(backblazeb2|amazonaws)\.com$", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : "us-east-1";

    public string Where => $"{_k.Bucket} at {_endpoint.Host}";
    public bool Synced => false;

    static string Esc(string s) => Uri.EscapeDataString(s);

    /// <summary>Amazon's Signature Version 4: the Authorization header for these headers (all of them are signed).</summary>
    internal static string Sign(string method, string path, string query, SortedDictionary<string, string> headers, string payloadHash,
        string keyId, string secret, string region, DateTime utc)
    {
        var day = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var names = string.Join(';', headers.Keys);
        var request = $"{method}\n{path}\n{query}\n{string.Concat(headers.Select(h => $"{h.Key}:{h.Value.Trim()}\n"))}\n{names}\n{payloadHash}";
        var scope = $"{day}/{region}/s3/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}\n{scope}\n{StorageFiles.Hash(Encoding.UTF8.GetBytes(request))}";
        var key = Encoding.UTF8.GetBytes("AWS4" + secret);
        foreach (var part in new[] { day, region, "s3", "aws4_request" }) key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        var signature = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign))).ToLowerInvariant();
        return $"AWS4-HMAC-SHA256 Credential={keyId}/{scope},SignedHeaders={names},Signature={signature}";
    }

    /// <summary>Sends one request, again after a hiccup; gives back the answer with its headers read. 404 comes back as an answer.</summary>
    async Task<HttpResponseMessage> SendAsync(HttpMethod method, string key, SortedDictionary<string, string> query, Func<HttpContent>? body, string payloadHash, CancellationToken ct)
    {
        var path = $"/{_k.Bucket}{(key.Length > 0 ? "/" + string.Join('/', key.Split('/').Select(Esc)) : "")}";
        var q = string.Join('&', query.Select(x => $"{Esc(x.Key)}={Esc(x.Value)}"));
        for (var attempt = 1; ; attempt++)
        {
            var now = DateTime.UtcNow;
            using var req = new HttpRequestMessage(method, new Uri(_endpoint, path + (q.Length > 0 ? "?" + q : "")));
            var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["host"] = _endpoint.IsDefaultPort ? _endpoint.Host : $"{_endpoint.Host}:{_endpoint.Port}",
                ["x-amz-content-sha256"] = payloadHash,
                ["x-amz-date"] = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
            };
            foreach (var h in headers.Where(h => h.Key != "host")) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            req.Headers.TryAddWithoutValidation("Authorization", Sign(method.Method, path, q, headers, payloadHash, _k.KeyId, _k.Secret, Region(_endpoint.Host), now));
            req.Content = body?.Invoke();
            HttpResponseMessage? res = null;
            try { res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (HttpRequestException) when (attempt < 4) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("The storage took too long to answer. Try again in a few minutes."); }
            if (res != null)
            {
                // Only a file that's looked for may be missing. A bucket that's gone says 404 too, and must not read as an empty world.
                if (res.IsSuccessStatusCode || (res.StatusCode == HttpStatusCode.NotFound && key.Length > 0 && method != HttpMethod.Put && !await BucketGoneAsync(res, ct))) return res;
                var busy = (int)res.StatusCode >= 500 || res.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
                if (!busy || attempt >= 4)
                {
                    var text = await res.Content.ReadAsStringAsync(ct);
                    res.Dispose();
                    throw new IOException(Explain(res.StatusCode, Regex.Match(text, "<Code>([A-Za-z0-9]+)</Code>").Groups[1].Value));
                }
                res.Dispose();
            }
            await Task.Delay(TimeSpan.FromSeconds(attempt * attempt), ct);
        }
    }

    static async Task<bool> BucketGoneAsync(HttpResponseMessage res, CancellationToken ct)
    {
        await res.Content.LoadIntoBufferAsync(); // read again for the message
        return (await res.Content.ReadAsStringAsync(ct)).Contains("<Code>NoSuchBucket</Code>", StringComparison.Ordinal);
    }

    /// <summary>The storage's own answer in words a host can act on.</summary>
    internal static string Explain(HttpStatusCode status, string code) => code switch
    {
        "NoSuchBucket" => "The storage has no bucket with that name.",
        "InvalidAccessKeyId" or "SignatureDoesNotMatch" or "Unauthorized" => "The storage doesn't accept this key. Paste the key ID and secret again, or make a new key.",
        "AccessDenied" => "This key isn't allowed to do that. It needs to read and write this bucket. If it worked before, whoever owns the storage may have removed it.",
        "RequestTimeTooSkewed" => "This PC's clock is wrong. Turn on Set time automatically in Windows, then try again.",
        "QuotaExceeded" or "ServiceQuotaExceeded" or "StorageCapExceeded" or "cap_exceeded" => "The storage is full.",
        _ => status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            ? "The storage refused. Check the key and the bucket's name, and that the storage isn't over its free limit."
            : $"The storage answered with an error ({(int)status}{(code.Length > 0 ? " " + code : "")}). Try again in a few minutes.",
    };

    static readonly string Empty = StorageFiles.Hash(Array.Empty<byte>());
    string Full(string key) => $"{_k.Prefix}/{key}";

    public async Task<List<ISharedStorage.Item>> ListAsync(string prefix, CancellationToken ct = default)
    {
        var items = new List<ISharedStorage.Item>();
        string? next = null;
        do
        {
            var q = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["list-type"] = "2", ["prefix"] = Full(prefix) };
            if (next != null) q["continuation-token"] = next;
            using var res = await SendAsync(HttpMethod.Get, "", q, null, Empty, ct);
            // Ages come from the storage's own clock: friends' PCs don't agree on the time.
            var now = res.Headers.Date?.UtcDateTime ?? DateTime.UtcNow;
            var (page, more) = ParseList(await res.Content.ReadAsStringAsync(ct), now);
            items.AddRange(page.Where(i => i.Key.StartsWith(_k.Prefix + "/")).Select(i => i with { Key = i.Key[(_k.Prefix.Length + 1)..] }));
            if (more != null && more == next) break;
            next = more;
        } while (next != null && items.Count < 1_000_000);
        return items;
    }

    internal static (List<ISharedStorage.Item> items, string? next) ParseList(string xml, DateTime now)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); } // .NET's reader fetches nothing a document points to
        catch (System.Xml.XmlException) { throw new IOException("The storage sent back something that isn't a file list. Check the endpoint."); }
        string? Value(XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value;
        var items = doc.Root!.Elements().Where(e => e.Name.LocalName == "Contents")
            .Select(e => new ISharedStorage.Item(Value(e, "Key") ?? "", long.TryParse(Value(e, "Size"), out var n) ? n : 0,
                DateTime.TryParse(Value(e, "LastModified"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? now - at : TimeSpan.Zero)).ToList();
        return (items, Value(doc.Root, "IsTruncated") == "true" ? Value(doc.Root, "NextContinuationToken") : null);
    }

    public async Task<byte[]?> ReadAsync(string key, int max, CancellationToken ct = default)
    {
        using var res = await SendAsync(HttpMethod.Get, Full(key), [], null, Empty, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        await using var from = await res.Content.ReadAsStreamAsync(ct);
        using var to = new MemoryStream();
        await Http.ReadAllAsync(from, 1 << 16, got =>
        {
            if (to.Length + got.Length > max) throw new IOException("The shared world has a file that's far bigger than it should be.");
            to.Write(got.Span);
            return ValueTask.CompletedTask;
        }, ct);
        return to.ToArray();
    }

    public async Task WriteAsync(string key, byte[] data, CancellationToken ct = default)
    {
        using var _ = await SendAsync(HttpMethod.Put, Full(key), [], () => new ByteArrayContent(data), StorageFiles.Hash(data), ct);
    }

    public async Task UploadAsync(string key, string file, string sha256, CancellationToken ct = default)
    {
        using var _ = await SendAsync(HttpMethod.Put, Full(key), [], () =>
        {
            var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17);
            return new StreamContent(f) { Headers = { ContentLength = f.Length } };
        }, sha256, ct);
    }

    public async Task<bool> DownloadAsync(string key, string file, string sha256, long size, CancellationToken ct = default)
    {
        using var res = await SendAsync(HttpMethod.Get, Full(key), [], null, Empty, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return false;
        await using var from = await res.Content.ReadAsStreamAsync(ct);
        await StorageFiles.SaveCheckedAsync(from, file, sha256, size, ct);
        return true;
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        using var _ = await SendAsync(HttpMethod.Delete, Full(key), [], null, Empty, ct);
    }
}

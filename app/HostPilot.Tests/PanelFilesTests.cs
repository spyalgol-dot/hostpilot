using System.IO.Compression;
using System.Net;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>How the panel's own files reach the window: small, and only when they've changed.</summary>
[Collection("Panels")]
public sealed class PanelFilesTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-files-").FullName;
    readonly string _code = string.Concat(Enumerable.Range(0, 400).Select(i => $"export const word{i} = 'the same words again';\n"));
    readonly int _port = Net.FreePort(43000);

    public PanelFilesTests()
    {
        File.WriteAllText(Path.Combine(_root, "index.html"), "<!doctype html>" + new string(' ', 2000));
        File.WriteAllText(Path.Combine(_root, "app.js"), _code);
        File.WriteAllBytes(Path.Combine(_root, "icon.png"), new byte[2000]);
    }

    public void Dispose() => Directory.Delete(_root, true);

    async Task<HttpResponseMessage> GetAsync(string path, string? accept, string? etag = null)
    {
        using var c = new HttpClient(new HttpClientHandler { UseProxy = false, AutomaticDecompression = DecompressionMethods.None });
        var ask = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_port}/{path}");
        if (accept != null) ask.Headers.TryAddWithoutValidation("Accept-Encoding", accept);
        if (etag != null) ask.Headers.TryAddWithoutValidation("If-None-Match", etag);
        return await c.SendAsync(ask);
    }

    [Fact]
    public async Task FilesArePackedAndAnswersAreNot()
    {
        await using var app = WebHost.Build(new ServerManager(new Hub()), _port, _root);
        await app.StartAsync();

        var small = await GetAsync("app.js", "gzip");
        Assert.Equal("gzip", small.Content.Headers.ContentEncoding.Single());
        var bytes = await small.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length < _code.Length / 4, $"{bytes.Length} of {_code.Length}");
        using (var open = new StreamReader(new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress)))
            Assert.Equal(_code, await open.ReadToEndAsync());
        Assert.Equal("no-cache", small.Headers.CacheControl!.ToString());
        Assert.Equal("gzip", (await GetAsync("", "gzip")).Content.Headers.ContentEncoding.Single());

        // Unchanged: nothing is sent again.
        Assert.Equal(HttpStatusCode.NotModified, (await GetAsync("app.js", "gzip", small.Headers.ETag!.ToString())).StatusCode);

        // A browser that can't unpack it, pictures, and everything about servers: as they are.
        Assert.Equal(_code, await (await GetAsync("app.js", null)).Content.ReadAsStringAsync());
        Assert.Empty((await GetAsync("icon.png", "gzip")).Content.Headers.ContentEncoding);
        Assert.Empty((await GetAsync("api/games", "gzip")).Content.Headers.ContentEncoding);
        await app.StopAsync();
    }
}

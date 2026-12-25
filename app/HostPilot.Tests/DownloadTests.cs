using System.Net;
using HostPilot.Core;

namespace HostPilot.Tests;

public sealed class DownloadTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-dl").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>Two servers can need the same Java or mod at the same moment.</summary>
    [Fact]
    public async Task TheSameFileTwiceAtOnceIsNoProblem()
    {
        var port = Net.FreePort(27900);
        using var web = new HttpListener();
        web.Prefixes.Add($"http://127.0.0.1:{port}/");
        web.Start();
        var body = new byte[300_000];
        new Random(5).NextBytes(body);
        var serve = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                var c = await web.GetContextAsync();
                c.Response.ContentLength64 = body.Length;
                await c.Response.OutputStream.WriteAsync(body.AsMemory(0, 1000));
                await Task.Delay(30);
                await c.Response.OutputStream.WriteAsync(body.AsMemory(1000));
                c.Response.Close();
            }
        });
        var file = Path.Combine(_dir, "java.zip");
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Http.DownloadAsync($"http://127.0.0.1:{port}/java.zip", file)));
        await serve;
        Assert.Equal(body, await File.ReadAllBytesAsync(file));
        Assert.Equal(file, Assert.Single(Directory.GetFiles(_dir)));
    }
}

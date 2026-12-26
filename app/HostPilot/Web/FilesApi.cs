using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>File manager (like every hosting panel has) and the server-list icon. Everything stays inside the server's folder.</summary>
public static class FilesApi
{
    const long MaxEdit = 2 << 20; // the editor is for configs, not worlds

    public static void Map(RouteGroupBuilder one, ServerManager mgr)
    {
        one.MapGet("/files", (string id, string? path) => Try(() =>
        {
            var dir = Resolve(mgr.Get(id).Dir,path);
            if (!Directory.Exists(dir)) throw new InvalidOperationException("That folder doesn't exist.");
            var d = new DirectoryInfo(dir);
            var entries = d.EnumerateDirectories().Select(x => new { name = x.Name, dir = true, size = 0L, modified = x.LastWriteTimeUtc })
                .Concat(d.EnumerateFiles().Select(x => new { name = x.Name, dir = false, size = x.Length, modified = x.LastWriteTimeUtc }))
                .OrderBy(x => !x.dir).ThenBy(x => x.name, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(Results.Ok(entries));
        }));
        one.MapGet("/files/read", (string id, string path) => Try(async () =>
        {
            var file = Resolve(mgr.Get(id).Dir,path);
            var info = new FileInfo(file);
            if (!info.Exists) throw new InvalidOperationException("That file doesn't exist.");
            if (info.Length > MaxEdit) throw new InvalidOperationException("Too big to edit here; download it instead.");
            var bytes = await File.ReadAllBytesAsync(file);
            if (bytes.AsSpan().Contains((byte)0)) throw new InvalidOperationException("That isn't a text file; download it instead.");
            return Results.Ok(new { text = Words(bytes) });
        }));
        one.MapPut("/files/write", (string id, FileWrite req) => Try(() =>
        {
            var file = Resolve(mgr.Get(id).Dir, req.Path);
            // An old settings file that isn't in UTF-8 stays as it is, or its other letters would turn into question marks.
            if (File.Exists(file) && new FileInfo(file).Length <= MaxEdit && !IsUtf8(File.ReadAllBytes(file)) && req.Text.All(c => c < 256))
                Files.WriteAtomic(file, System.Text.Encoding.Latin1.GetBytes(req.Text));
            else Files.WriteAtomic(file, req.Text);
            return Task.FromResult(Results.Ok());
        }));
        one.MapGet("/files/download", (string id, string path) => Try(() =>
        {
            var file = Resolve(mgr.Get(id).Dir,path);
            if (!File.Exists(file)) throw new InvalidOperationException("That file doesn't exist.");
            // FileShare.ReadWrite: logs and worlds are open in the running server.
            var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Task.FromResult(Results.File(stream, "application/octet-stream", Path.GetFileName(file)));
        }));
        // Raw request body, like the modpack upload.
        one.MapPost("/files/upload", (HttpContext ctx, string id, string path, string name) => Try(async () =>
        {
            ctx.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = 1L << 30;
            var dest = Resolve(mgr.Get(id).Dir,Path.Combine(path ?? "", Path.GetFileName(name)));
            var tmp = dest + ".upload";
            try
            {
                await using (var f = File.Create(tmp)) await ctx.Request.Body.CopyToAsync(f);
                Files.MoveOver(tmp, dest);
            }
            catch { File.Delete(tmp); throw; }
            return Results.Ok();
        }));
        one.MapPost("/files/mkdir", (string id, PathRequest req) => Try(() =>
        {
            Directory.CreateDirectory(Resolve(mgr.Get(id).Dir,req.Path));
            return Task.FromResult(Results.Ok());
        }));
        one.MapPost("/files/rename", (string id, RenameRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            var (from, to) = (Resolve(s.Dir,req.From), Resolve(s.Dir,req.To));
            if (from == Path.GetFullPath(s.Dir)) throw new InvalidOperationException("Rename the server from Settings instead.");
            // Only the capitals may differ: then "there already" is the file itself.
            if (!from.Equals(to, StringComparison.OrdinalIgnoreCase) && (File.Exists(to) || Directory.Exists(to))) throw new InvalidOperationException("Something with that name is already there.");
            Files.Move(from, to);
            return Task.FromResult(Results.Ok());
        }));
        one.MapPost("/files/delete", (string id, PathRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            var target = Resolve(s.Dir,req.Path);
            if (target == Path.GetFullPath(s.Dir)) throw new InvalidOperationException("Delete the server from Settings instead.");
            if (Directory.Exists(target)) Directory.Delete(target, true); else File.Delete(target);
            return Task.FromResult(Results.Ok());
        }));

        one.MapGet("/icon", (string id) =>
        {
            var file = Path.Combine(mgr.Get(id).Dir, "server-icon.png");
            return File.Exists(file) ? Results.File(File.ReadAllBytes(file), "image/png") : Results.NotFound();
        });
        // Minecraft only shows a 64×64 PNG. The panel crops and shrinks the picture before it sends it.
        one.MapPost("/icon", (HttpContext ctx, string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            if (!IsIcon(ms.ToArray())) throw new InvalidOperationException("That isn't a picture HostPilot can use. Try a PNG or JPG.");
            await File.WriteAllBytesAsync(Path.Combine(s.Dir, "server-icon.png"), ms.ToArray());
            s.Push();
            return Results.Ok();
        }));
        one.MapDelete("/icon", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            File.Delete(Path.Combine(s.Dir, "server-icon.png"));
            s.Push();
            return Task.FromResult(Results.Ok());
        }));
    }

    static readonly System.Text.UTF8Encoding Strict = new(false, true);

    static bool IsUtf8(byte[] bytes)
    {
        try { Strict.GetCharCount(bytes); return true; }
        catch (System.Text.DecoderFallbackException) { return false; }
    }

    internal static string Words(byte[] bytes) => (IsUtf8(bytes) ? System.Text.Encoding.UTF8 : System.Text.Encoding.Latin1).GetString(bytes);

    /// <summary>A PNG of exactly 64 by 64: Minecraft ignores any other size.</summary>
    internal static bool IsIcon(byte[] png) => png.Length is > 57 and < 256 * 1024 && png.AsSpan(0, 8).SequenceEqual((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
        && png.AsSpan(12, 4).SequenceEqual("IHDR"u8) && png.AsSpan(16, 8).SequenceEqual((byte[])[0, 0, 0, 64, 0, 0, 0, 64]);

    /// <summary>A path inside the server's folder, or an error: "..", absolute paths and drive letters can't escape it.</summary>
    public static string Resolve(string dir, string? rel)
    {
        var root = Path.GetFullPath(dir);
        var full = Path.GetFullPath(Path.Combine(root, (rel ?? "").Replace('\\', '/').TrimStart('/')));
        // A drive letter points elsewhere on Windows and is just an odd name on Linux: never meant either way.
        var drive = rel is { Length: > 1 } && rel[1] == ':' && char.IsAsciiLetter(rel[0]);
        if (drive || full != root && !full.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("That path is outside the server's folder.");
        return full;
    }
}

public sealed record FileWrite(string Path, string Text);
public sealed record PathRequest(string Path);
public sealed record RenameRequest(string From, string To);

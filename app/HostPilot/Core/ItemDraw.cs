using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

namespace HostPilot.Core;

/// <summary>A picture as plain colours: 4 bytes a pixel (red, green, blue, see-through).</summary>
public sealed record Bitmap4(int Width, int Height, byte[] Rgba);

/// <summary>
/// Reads and writes PNG files. Its own small reader because the pictures come from mod jars anyone can make: nothing
/// native touches them, and what one may cost is fixed up front.
/// </summary>
public static class Png
{
    public const int MaxSide = 8192, MaxPixels = 4 * 1024 * 1024;
    static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool Is(ReadOnlySpan<byte> file) => file.StartsWith(Signature);

    /// <summary>The picture, or null when the file is damaged, too big or of a kind nobody uses.</summary>
    public static Bitmap4? Read(byte[] file)
    {
        try { return ReadOrThrow(file); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException) { return null; }
    }

    static Bitmap4? ReadOrThrow(byte[] file)
    {
        if (!Is(file)) return null;
        int w = 0, h = 0, depth = 0, kind = 0;
        var woven = false;
        byte[] palette = [], clear = [];
        using var packed = new MemoryStream();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            if (size < 0 || size > file.Length - at - 12) return null;
            var data = file.AsSpan(at + 8, size);
            switch (System.Text.Encoding.ASCII.GetString(file, at + 4, 4))
            {
                case "IHDR":
                    (w, h) = (BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]));
                    (depth, kind) = (data[8], data[9]);
                    if (w is < 1 or > MaxSide || h is < 1 or > MaxSide || (long)w * h > MaxPixels || data[12] > 1) return null;
                    woven = data[12] == 1;
                    if (depth is not (1 or 2 or 4 or 8 or 16)) return null;
                    break;
                case "PLTE": palette = data.ToArray(); break;
                case "tRNS": clear = data.ToArray(); break;
                case "IDAT": packed.Write(data); break;
                case "IEND": at = file.Length; continue;
            }
            at += size + 12;
        }
        var channels = kind switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (w == 0 || channels == 0) return null;
        int bits = channels * depth, back = Math.Max(1, bits / 8);
        // An interlaced file is seven smaller pictures, each with every so many pixels of the whole one.
        (int x, int y, int dx, int dy)[] passes = woven ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)] : [(0, 0, 1, 1)];
        var rgba = new byte[w * h * 4];
        var max = (1 << Math.Min(depth, 8)) - 1;
        packed.Position = 0;
        using var z = new ZLibStream(packed, CompressionMode.Decompress);
        foreach (var pass in passes)
        {
            int wide = (w - pass.x + pass.dx - 1) / pass.dx, high = (h - pass.y + pass.dy - 1) / pass.dy, stride = (wide * bits + 7) / 8;
            if (wide <= 0 || high <= 0) continue;
            // Read exactly what this size needs, however much more the file would unpack to.
            var rows = new byte[(stride + 1) * high];
            z.ReadExactly(rows);
            byte[] prev = new byte[stride], row = new byte[stride];
            for (var y = 0; y < high; y++)
            {
                var from = y * (stride + 1);
                var filter = rows[from];
                for (var x = 0; x < stride; x++)
                {
                    int raw = rows[from + 1 + x], a = x >= back ? row[x - back] : 0, b = prev[x], c = x >= back ? prev[x - back] : 0;
                    row[x] = (byte)(raw + filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => 0 });
                }
                int Sample(int x, int ch) => depth switch
                {
                    8 => row[x * channels + ch],
                    16 => row[(x * channels + ch) * 2],
                    _ => row[x * depth / 8] >> (8 - depth - x * depth % 8) & max,
                };
                for (var x = 0; x < wide; x++)
                {
                    var to = ((pass.y + y * pass.dy) * w + pass.x + x * pass.dx) * 4;
                    int r, g, b, alpha = 255;
                    if (kind == 3)
                    {
                        var i = Sample(x, 0);
                        if (i * 3 + 2 >= palette.Length) return null;
                        (r, g, b) = (palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]);
                        if (i < clear.Length) alpha = clear[i];
                    }
                    else if (kind is 0 or 4)
                    {
                        var v = Sample(x, 0);
                        if (kind == 4) alpha = Sample(x, 1);
                        else if (clear.Length >= 2 && depth <= 8 && v == clear[1]) alpha = 0;
                        r = g = b = v * 255 / max;
                    }
                    else
                    {
                        (r, g, b) = (Sample(x, 0), Sample(x, 1), Sample(x, 2));
                        if (kind == 6) alpha = Sample(x, 3);
                        else if (clear.Length >= 6 && depth == 8 && r == clear[1] && g == clear[3] && b == clear[5]) alpha = 0;
                    }
                    (rgba[to], rgba[to + 1], rgba[to + 2], rgba[to + 3]) = ((byte)r, (byte)g, (byte)b, (byte)alpha);
                }
                (prev, row) = (row, prev);
            }
        }
        return new(w, h, rgba);
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    public static byte[] Write(Bitmap4 picture)
    {
        using var o = new MemoryStream();
        o.Write(Signature);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, picture.Width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), picture.Height);
        (head[8], head[9]) = (8, 6);
        Chunk(o, "IHDR", head);
        using var data = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionLevel.Fastest, true))
            for (var y = 0; y < picture.Height; y++)
            {
                z.WriteByte(0);
                z.Write(picture.Rgba, y * picture.Width * 4, picture.Width * 4);
            }
        Chunk(o, "IDAT", data.ToArray());
        Chunk(o, "IEND", []);
        return o.ToArray();
    }

    static void Chunk(Stream o, string name, byte[] data)
    {
        Span<byte> n = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(n, data.Length);
        o.Write(n);
        byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(name), .. data];
        o.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(n, Crc(body));
        o.Write(n);
    }

    static uint Crc(byte[] data)
    {
        var c = uint.MaxValue;
        foreach (var b in data)
        {
            c ^= b;
            for (var i = 0; i < 8; i++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1;
        }
        return ~c;
    }
}

/// <summary>
/// One flat side of an item: three of its corners (top left, top right, bottom left) in Minecraft's own units (a block is
/// 16 wide, its middle at 8), where each lies on the texture (0 to 1), and how it's coloured. Half is only the triangle
/// between the three.
/// </summary>
public readonly record struct Side(Vector3 A, Vector3 B, Vector3 C, Vector2 Ua, Vector2 Ub, Vector2 Uc, Bitmap4 Texture, uint Tint, float Light, bool BothWays, bool Half = false);

/// <summary>Draws an item's sides the way the inventory shows them: straight on, no perspective, the nearest pixel wins.</summary>
public static class ItemDraw
{
    public const int Size = 64;

    /// <summary>Sides already turned to face the viewer: x right, y up, z towards you, the middle of the slot at 0.</summary>
    public static Bitmap4? Draw(IReadOnlyList<Side> sides)
    {
        var rgba = new byte[Size * Size * 4];
        var near = new float[Size * Size];
        Array.Fill(near, float.NegativeInfinity);
        var glass = new List<(float z, int side)>();
        var any = false;
        for (var i = 0; i < sides.Count; i++)
            if (Fill(sides[i], rgba, near, false, ref any)) glass.Add(((sides[i].B.Z + sides[i].C.Z) / 2, i));
        // See-through pixels go on last, the far ones first.
        foreach (var (_, i) in glass.OrderBy(g => g.z)) Fill(sides[i], rgba, near, true, ref any);
        return any ? new(Size, Size, rgba) : null;
    }

    /// <summary>Draws one side's solid pixels, or its see-through ones. True when it has see-through ones left to draw.</summary>
    static bool Fill(in Side s, byte[] rgba, float[] near, bool seeThrough, ref bool any)
    {
        const float scale = Size / 16f, mid = Size / 2f;
        Vector3 e1 = s.B - s.A, e2 = s.C - s.A;
        // Top left, top right, bottom left: seen from the front, the turn from the first edge to the second is clockwise.
        var det = e1.X * e2.Y - e1.Y * e2.X;
        if (MathF.Abs(det) < 1e-4f || det > 0 && !s.BothWays) return false;
        var d = s.A + e1 + e2;
        float x0 = Min(s.A.X, s.B.X, s.C.X, d.X), x1 = Max(s.A.X, s.B.X, s.C.X, d.X), y0 = Min(s.A.Y, s.B.Y, s.C.Y, d.Y), y1 = Max(s.A.Y, s.B.Y, s.C.Y, d.Y);
        if (!float.IsFinite(x0 + x1 + y0 + y1)) return false;
        int px0 = Pixel(mid + x0 * scale), px1 = Pixel(mid + x1 * scale), py0 = Pixel(mid - y1 * scale), py1 = Pixel(mid - y0 * scale);
        var (tex, more) = (s.Texture, false);
        float tr = (s.Tint >> 16 & 255) / 255f * s.Light, tg = (s.Tint >> 8 & 255) / 255f * s.Light, tb = (s.Tint & 255) / 255f * s.Light;
        for (var py = py0; py <= py1; py++)
            for (var px = px0; px <= px1; px++)
            {
                float x = (px + .5f - mid) / scale - s.A.X, y = (mid - py - .5f) / scale - s.A.Y;
                float u = (x * e2.Y - y * e2.X) / det, v = (e1.X * y - e1.Y * x) / det;
                if (u < 0 || u > 1 || v < 0 || v > 1 || s.Half && u + v > 1.0001f) continue;
                var z = s.A.Z + u * e1.Z + v * e2.Z;
                var at = py * Size + px;
                if (z < near[at] - 1e-3f) continue;
                var uv = s.Ua + u * (s.Ub - s.Ua) + v * (s.Uc - s.Ua);
                int tx = Math.Clamp((int)(uv.X * tex.Width), 0, tex.Width - 1), ty = Math.Clamp((int)(uv.Y * tex.Height), 0, tex.Height - 1);
                var t = (ty * tex.Width + tx) * 4;
                int alpha = tex.Rgba[t + 3], o = at * 4;
                if (alpha < 26) continue;
                if (alpha < 250 != seeThrough) { more |= !seeThrough; continue; }
                float r = tex.Rgba[t] * tr, g = tex.Rgba[t + 1] * tg, b = tex.Rgba[t + 2] * tb;
                any = true;
                if (!seeThrough)
                {
                    near[at] = z;
                    (rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]) = ((byte)r, (byte)g, (byte)b, 255);
                    continue;
                }
                float a = alpha / 255f, under = rgba[o + 3] / 255f * (1 - a), all = a + under;
                rgba[o] = (byte)((r * a + rgba[o] * under) / all);
                rgba[o + 1] = (byte)((g * a + rgba[o + 1] * under) / all);
                rgba[o + 2] = (byte)((b * a + rgba[o + 2] * under) / all);
                rgba[o + 3] = (byte)(all * 255);
            }
        return more;
    }

    static int Pixel(float v) => (int)Math.Clamp(v, 0, Size - 1);
    static float Min(float a, float b, float c, float d) => MathF.Min(MathF.Min(a, b), MathF.Min(c, d));
    static float Max(float a, float b, float c, float d) => MathF.Max(MathF.Max(a, b), MathF.Max(c, d));
}

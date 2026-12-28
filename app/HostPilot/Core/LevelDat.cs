using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace HostPilot.Core;

/// <summary>
/// The few things HostPilot wants to know from a world's level.dat: which Minecraft last saved it, and on what kind of
/// server. The file can come from anywhere, so it is read with limits and anything odd just means "unknown".
/// </summary>
public sealed record LevelDat(string? Name, string? McVersion, bool Snapshot, string[] Brands, bool Bedrock)
{
    static readonly LevelDat Nothing = new(null, null, false, [], false);
    /// <summary>Where new players start, when the file says so.</summary>
    public (int x, int y, int z)? Spawn { get; private init; }
    const int MaxBytes = 64 << 20, MaxDepth = 64;

    public static LevelDat Read(string worldDir)
    {
        var file = Path.Combine(worldDir, "level.dat");
        try
        {
            using var f = File.OpenRead(file);
            // Java Edition packs the file with gzip. Bedrock (phones, consoles, Windows app) doesn't, and keeps its chunks in db/.
            if (f.ReadByte() != 0x1f || f.ReadByte() != 0x8b) return Nothing with { Bedrock = Directory.Exists(Path.Combine(worldDir, "db")) };
            f.Position = 0;
            using var gz = new GZipStream(f, CompressionMode.Decompress);
            using var all = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = gz.Read(buffer)) > 0;)
            {
                if (all.Length + n > MaxBytes) return Nothing;
                all.Write(buffer, 0, n);
            }
            var r = new Reader(all.ToArray());
            if (r.Byte() != 10) return Nothing;
            r.Text();
            r.Compound("", 0);
            return new(r.Texts.GetValueOrDefault("/Data/LevelName"), r.Texts.GetValueOrDefault("/Data/Version/Name"),
                r.Bytes.GetValueOrDefault("/Data/Version/Snapshot") != 0, r.Brands.ToArray(), false)
            { Spawn = r.Spawn is [{ } x, { } y, { } z] ? (x, y, z) : null };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return Nothing; }
    }

    /// <summary>Walks the whole tree (NBT has no index), keeping only what sits right under Data and Data/Version.</summary>
    sealed class Reader(byte[] data)
    {
        int _at;
        public readonly Dictionary<string, string> Texts = [];
        public readonly Dictionary<string, byte> Bytes = [];
        public readonly List<string> Brands = [];
        public readonly int?[] Spawn = [null, null, null];

        ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || n > data.Length - _at) throw new InvalidDataException();
            _at += n;
            return data.AsSpan(_at - n, n);
        }

        public byte Byte() => Take(1)[0];
        int Int() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        public string Text() => Encoding.UTF8.GetString(Take(BinaryPrimitives.ReadUInt16BigEndian(Take(2))));

        void Skip(long bytes)
        {
            if (bytes < 0 || bytes > data.Length - _at) throw new InvalidDataException();
            _at += (int)bytes;
        }

        public void Compound(string path, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException();
            for (byte type; (type = Byte()) != 0;) Value(type, depth < 4 ? $"{path}/{Text()}" : Text(), depth + 1);
        }

        void Value(byte type, string path, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException();
            switch (type)
            {
                case 1: { var b = Byte(); if (path == "/Data/Version/Snapshot") Bytes[path] = b; break; }
                case 2: Skip(2); break;
                case 3 or 5:
                    var number = Int();
                    if (type == 3 && path is "/Data/SpawnX" or "/Data/SpawnY" or "/Data/SpawnZ") Spawn[path[^1] - 'X'] = number;
                    break;
                case 4 or 6: Skip(8); break;
                case 7: Skip(Int()); break;
                case 8:
                    var text = Text();
                    if (path is "/Data/LevelName" or "/Data/Version/Name") Texts[path] = text;
                    else if (path == "/Data/ServerBrands" && Brands.Count < 32) Brands.Add(text);
                    break;
                case 9:
                {
                    var (of, count) = (Byte(), Int());
                    if (of == 0 || count <= 0) break;
                    if (count > data.Length - _at) throw new InvalidDataException(); // every element takes a byte at least
                    for (var i = 0; i < count; i++) Value(of, path, depth + 1);
                    break;
                }
                case 10: Compound(path, depth); break;
                case 11:
                    var ints = Int();
                    if (path == "/Data/spawn/pos" && ints == 3) for (var i = 0; i < 3; i++) Spawn[i] = Int(); // since 1.21.9
                    else Skip(4L * ints);
                    break;
                case 12: Skip(8L * Int()); break;
                default: throw new InvalidDataException();
            }
        }
    }
}

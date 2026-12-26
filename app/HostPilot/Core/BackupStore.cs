using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace HostPilot.Core;

/// <summary>
/// Small backups: a backup is a list of files (.hpb), and what's in those files is kept once, in pieces, in packs that
/// all backups in the folder share. A backup only adds the pieces that changed. Any backup can go without hurting the
/// others: a piece stays as long as one list needs it. The whole folder can be copied elsewhere and read there.
/// With a password every list, piece and index is encrypted (AES-GCM), and pieces are named with a keyed hash, so the
/// folder only tells how much there is.
/// </summary>
public sealed class BackupStore
{
    public const string Extension = ".hpb";
    /// <summary>World files are rewritten in place, so equal pieces at fixed places find most of what didn't change.</summary>
    internal const int Piece = 1 << 20;
    internal static long PackSize = 256L << 20;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record Entry(string Path, long Size, DateTime Time, List<string> Pieces);
    /// <param name="Added">Bytes this backup added to the folder.</param>
    public sealed record Listing(int Format, List<Entry> Files, long Added);

    sealed record Place(string Pack, long At, int Length, int Size);

    readonly string _dir;
    readonly byte[]? _key;
    readonly Dictionary<string, List<Place>> _pieces = [];

    readonly HashSet<string> _broken = []; // places a test found damaged: never read or counted on again

    string Packs => System.IO.Path.Combine(_dir, "packs");
    string Broken => System.IO.Path.Combine(Packs, "broken.txt");
    static string Spot(string pack, Place p) => $"{System.IO.Path.GetFileName(pack)} {p.At}";

    /// <param name="key">The folder's key when it's locked. Without it, locked packs are left out.</param>
    public BackupStore(string dir, byte[]? key)
    {
        (_dir, _key) = (dir, key);
        if (!Directory.Exists(Packs)) return;
        if (File.Exists(Broken)) _broken = [.. File.ReadAllLines(Broken)];
        foreach (var pack in new DirectoryInfo(Packs).GetFiles("*.pack").OrderBy(f => f.Name))
            foreach (var (name, place) in Index(pack.FullName))
                Add(name, place);
    }

    void Add(string name, Place place)
    {
        if (_pieces.TryGetValue(name, out var places)) places.Add(place);
        else _pieces[name] = [place];
    }

    // ---------- the pieces' own format ----------

    const int Nonce = 12, Tag = 16;

    static byte[] Seal(byte[] key, ReadOnlySpan<byte> data)
    {
        var all = new byte[Nonce + data.Length + Tag];
        RandomNumberGenerator.Fill(all.AsSpan(0, Nonce));
        using var aes = new AesGcm(key, Tag);
        aes.Encrypt(all.AsSpan(0, Nonce), data, all.AsSpan(Nonce, data.Length), all.AsSpan(Nonce + data.Length));
        return all;
    }

    static byte[] Unseal(byte[] key, ReadOnlySpan<byte> all)
    {
        if (all.Length < Nonce + Tag) throw new InvalidDataException();
        var data = new byte[all.Length - Nonce - Tag];
        try
        {
            using var aes = new AesGcm(key, Tag);
            aes.Decrypt(all[..Nonce], all.Slice(Nonce, data.Length), all[^Tag..], data);
        }
        catch (CryptographicException) { throw new InvalidDataException(); }
        return data;
    }

    /// <summary>One byte says whether the rest is squeezed. Region files already are, and then it's stored as it is.</summary>
    static byte[] Squeeze(ReadOnlySpan<byte> data)
    {
        using var to = new MemoryStream(data.Length / 2 + 64);
        to.WriteByte(1);
        using (var z = new DeflateStream(to, CompressionLevel.Fastest, true)) z.Write(data);
        if (to.Length < data.Length * 0.95) return to.ToArray();
        var plain = new byte[data.Length + 1];
        data.CopyTo(plain.AsSpan(1));
        return plain;
    }

    static byte[] Unsqueeze(ReadOnlySpan<byte> data, int max)
    {
        if (data.Length == 0) throw new InvalidDataException();
        if (data[0] == 0) return data[1..].ToArray();
        using var z = new DeflateStream(new MemoryStream(data[1..].ToArray()), CompressionMode.Decompress);
        using var to = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = z.Read(buffer)) > 0;)
        {
            if (to.Length + n > max) throw new InvalidDataException();
            to.Write(buffer, 0, n);
        }
        return to.ToArray();
    }

    string Name(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(_key == null ? SHA256.HashData(data) : HMACSHA256.HashData(_key, data)).ToLowerInvariant();

    static ReadOnlySpan<byte> PackMagic => "HPPACK1"u8;
    static ReadOnlySpan<byte> ListMagic => "HPLIST1"u8;
    const int Head = 8; // the magic and one byte: locked or not
    const int Row = 32 + 8 + 4 + 4;

    /// <summary>What's in a pack. One that was cut off or isn't ours has nothing in it.</summary>
    List<(string name, Place place)> Index(string pack)
    {
        try
        {
            using var f = File.OpenRead(pack);
            var head = new byte[Head];
            f.ReadExactly(head);
            if (!head.AsSpan(0, 7).SequenceEqual(PackMagic) || head[7] == 1 != (_key != null)) return [];
            f.Seek(-8, SeekOrigin.End);
            var foot = new byte[8];
            f.ReadExactly(foot);
            var at = BinaryPrimitives.ReadInt64LittleEndian(foot);
            if (at < Head || at > f.Length - 8 || f.Length - 8 - at > 512 << 20) return [];
            f.Position = at;
            var rows = new byte[f.Length - 8 - at];
            f.ReadExactly(rows);
            if (_key != null) rows = Unseal(_key, rows);
            if (rows.Length % Row != 0) return [];
            var list = new List<(string, Place)>(rows.Length / Row);
            for (var i = 0; i < rows.Length; i += Row)
            {
                var r = rows.AsSpan(i, Row);
                var place = new Place(pack, BinaryPrimitives.ReadInt64LittleEndian(r[32..]), BinaryPrimitives.ReadInt32LittleEndian(r[40..]), BinaryPrimitives.ReadInt32LittleEndian(r[44..]));
                if (place.At < Head || place.Length < 1 || place.At + place.Length > at || place.Size is < 0 or > Piece) return [];
                if (!_broken.Contains(Spot(pack, place))) list.Add((Convert.ToHexString(r[..32]).ToLowerInvariant(), place));
            }
            return list;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Writes packs, each under its own name only once it's complete and on the disk.</summary>
    sealed class Writer(BackupStore store, string stamp) : IDisposable
    {
        FileStream? _f;
        string _path = "";
        readonly List<(string name, Place place)> _rows = [];
        readonly List<string> _made = [];
        public long Written { get; private set; }

        public void Put(string name, byte[] stored, int size)
        {
            if (_f == null)
            {
                Directory.CreateDirectory(store.Packs);
                _path = System.IO.Path.Combine(store.Packs, $"{stamp}-{Guid.NewGuid().ToString("n")[..8]}.pack");
                _f = File.Create(_path + ".part");
                _f.Write(PackMagic);
                _f.WriteByte((byte)(store._key == null ? 0 : 1));
            }
            _rows.Add((name, new Place(_path, _f.Position, stored.Length, size)));
            _f.Write(stored);
            Written += stored.Length;
            if (_f.Position > PackSize) Close();
        }

        public void Close()
        {
            if (_f == null) return;
            var rows = new byte[_rows.Count * Row];
            for (var i = 0; i < _rows.Count; i++)
            {
                var r = rows.AsSpan(i * Row, Row);
                Convert.FromHexString(_rows[i].name).CopyTo(r);
                BinaryPrimitives.WriteInt64LittleEndian(r[32..], _rows[i].place.At);
                BinaryPrimitives.WriteInt32LittleEndian(r[40..], _rows[i].place.Length);
                BinaryPrimitives.WriteInt32LittleEndian(r[44..], _rows[i].place.Size);
            }
            var foot = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(foot, _f.Position);
            _f.Write(store._key == null ? rows : Seal(store._key, rows));
            _f.Write(foot);
            _f.Flush(true);
            _f.Dispose();
            _f = null;
            Files.MoveOver(_path + ".part", _path);
            _made.Add(_path);
            foreach (var (name, place) in _rows) store.Add(name, place);
            _rows.Clear();
        }

        /// <summary>A backup that didn't work out leaves nothing behind.</summary>
        public void Undo()
        {
            Dispose();
            foreach (var pack in _made)
                try { File.Delete(pack); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // nothing uses it: the next clean-up takes it
        }

        public void Dispose()
        {
            if (_f == null) return;
            _f.Dispose();
            _f = null;
            File.Delete(_path + ".part");
        }
    }

    // ---------- making and reading a backup ----------

    /// <summary>Takes a backup. Returns the files another program held, so they're not in it.</summary>
    public List<string> Create(string file, IEnumerable<(string path, string rel)> files, CancellationToken ct = default)
    {
        var (entries, missed, buffer) = (new List<Entry>(), new List<string>(), new byte[Piece]);
        var fresh = new HashSet<string>();
        using var to = new Writer(this, System.IO.Path.GetFileNameWithoutExtension(file)[..15]);
        try
        {
            foreach (var (path, rel) in files)
            {
                ct.ThrowIfCancellationRequested();
                FileStream src;
                // Files the server holds exclusively (rare) or that vanished since the folder was listed.
                try { src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (File.Exists(path)) missed.Add(rel);
                    continue;
                }
                using (src)
                {
                    var (pieces, size, whole) = (new List<string>(), 0L, true);
                    while (true)
                    {
                        int n;
                        try { n = src.ReadAtLeast(buffer, Piece, false); }
                        catch (IOException) { whole = false; break; } // a database locks its file without closing it to others
                        if (n == 0) break;
                        ct.ThrowIfCancellationRequested();
                        var data = buffer.AsSpan(0, n);
                        var name = Name(data);
                        pieces.Add(name);
                        size += n;
                        if (_pieces.ContainsKey(name) || !fresh.Add(name)) continue;
                        var stored = Squeeze(data);
                        to.Put(name, _key == null ? stored : Seal(_key, stored), n);
                    }
                    if (whole) entries.Add(new(rel, size, File.GetLastWriteTimeUtc(path), pieces));
                    else missed.Add(rel);
                }
            }
            to.Close();
            WriteList(file, new Listing(1, entries, to.Written));
        }
        catch
        {
            to.Undo();
            throw;
        }
        return missed;
    }

    void WriteList(string file, Listing list)
    {
        using var body = new MemoryStream();
        using (var z = new GZipStream(body, CompressionLevel.Optimal, true)) JsonSerializer.Serialize(z, list, Json);
        try
        {
            using (var f = File.Create(file + ".part"))
            {
                f.Write(ListMagic);
                f.WriteByte((byte)(_key == null ? 0 : 1));
                f.Write(_key == null ? body.ToArray() : Seal(_key, body.ToArray()));
                f.Flush(true);
            }
            Files.MoveOver(file + ".part", file);
        }
        catch
        {
            File.Delete(file + ".part");
            throw;
        }
    }

    public static bool IsLocked(string file)
    {
        using var f = File.OpenRead(file);
        var head = new byte[Head];
        return f.ReadAtLeast(head, Head, false) == Head && head.AsSpan(0, 7).SequenceEqual(ListMagic) && head[7] == 1;
    }

    /// <summary>A backup's list of files. Throws InvalidDataException when it's damaged or the key is wrong.</summary>
    public static Listing Read(string file, byte[]? key)
    {
        var all = File.ReadAllBytes(file);
        if (all.Length < Head || !all.AsSpan(0, 7).SequenceEqual(ListMagic)) throw new InvalidDataException();
        var body = all.AsSpan(Head);
        if (all[7] == 1) body = Unseal(key ?? throw new InvalidDataException(), body);
        try
        {
            using var z = new GZipStream(new MemoryStream(body.ToArray()), CompressionMode.Decompress);
            var list = JsonSerializer.Deserialize<Listing>(z, Json);
            if (list is not { Format: 1, Files: not null } || list.Files.Any(e => e is not { Path: not null, Pieces: not null })) throw new InvalidDataException();
            return list;
        }
        catch (JsonException) { throw new InvalidDataException(); }
    }

    /// <summary>One piece, checked against its name. A second good copy in another pack stands in for a broken one.</summary>
    byte[] Get(string name, Readers readers, List<Place>? broken = null)
    {
        foreach (var p in _pieces.GetValueOrDefault(name) ?? [])
            try
            {
                var stored = new byte[p.Length];
                var f = readers.Open(p.Pack);
                f.Position = p.At;
                f.ReadExactly(stored);
                var data = Unsqueeze(_key == null ? stored : Unseal(_key, stored), Piece);
                if (data.Length == p.Size && Name(data) == name) return data;
                broken?.Add(p);
            }
            catch (Exception e) when (e is IOException or InvalidDataException) // try the next copy
            {
                if (e is InvalidDataException or EndOfStreamException) broken?.Add(p); // not a drive that's just away
            }
        throw new InvalidDataException();
    }

    sealed class Readers : IDisposable
    {
        readonly Dictionary<string, FileStream> _open = [];
        public FileStream Open(string pack) => _open.TryGetValue(pack, out var f) ? f : _open[pack] = File.OpenRead(pack);
        public void Dispose() { foreach (var f in _open.Values) f.Dispose(); }
    }

    /// <summary>Reads files out of a backup, checking every piece; write decides what happens with them.</summary>
    public void Extract(IEnumerable<Entry> files, Func<Entry, Stream?> write, CancellationToken ct = default)
    {
        using var readers = new Readers();
        foreach (var e in files)
        {
            using var to = write(e);
            long size = 0;
            foreach (var name in e.Pieces)
            {
                ct.ThrowIfCancellationRequested();
                var data = Get(name, readers);
                size += data.Length;
                to?.Write(data);
            }
            if (size != e.Size) throw new InvalidDataException();
        }
    }

    /// <summary>Notes every damaged piece a backup leans on, so the next backup stores it again instead of trusting it.</summary>
    public void Distrust(IEnumerable<Entry> files, CancellationToken ct = default)
    {
        var broken = new List<Place>();
        using (var readers = new Readers())
            foreach (var name in files.SelectMany(e => e.Pieces).Distinct())
            {
                ct.ThrowIfCancellationRequested();
                try { Get(name, readers, broken); } catch (InvalidDataException) { }
            }
        if (broken.Count > 0) File.AppendAllLines(Broken, broken.Select(p => Spot(p.Pack, p)));
    }

    // ---------- making room ----------

    /// <summary>
    /// Forgets pieces no list needs. A pack goes when nothing in it is needed (or another pack has it all); one that's
    /// mostly unneeded gives what's left to a new pack first.
    /// </summary>
    /// <param name="move">False where packs should stay the way they came (the second copy).</param>
    public void Clean(bool move, CancellationToken ct = default)
    {
        if (!Directory.Exists(Packs)) return;
        var needed = new HashSet<string>();
        foreach (var list in Directory.GetFiles(_dir, "*" + Extension))
        {
            if (IsLocked(list) != (_key != null)) continue; // needs the other kind of packs, which aren't touched here
            try { foreach (var e in Read(list, _key).Files) needed.UnionWith(e.Pieces); }
            catch (InvalidDataException) { return; } // can't tell what a damaged list needs: keep everything
        }
        foreach (var part in Directory.GetFiles(Packs, "*.part")) File.Delete(part);

        var packs = Directory.GetFiles(Packs, "*.pack").Order().Select(p => (pack: p, rows: Index(p))).Where(p => p.rows.Count > 0).ToList();
        var times = new Dictionary<string, int>();
        foreach (var name in packs.SelectMany(p => p.rows).Select(r => r.name)) times[name] = times.GetValueOrDefault(name) + 1;
        using var readers = new Readers();
        var gone = new List<string>();
        using (var to = new Writer(this, DateTime.Now.ToString("yyyyMMdd-HHmmss")))
        {
            foreach (var (pack, rows) in packs)
            {
                ct.ThrowIfCancellationRequested();
                var only = rows.Where(r => needed.Contains(r.name) && times[r.name] == 1).ToList();
                if (only.Count > 0 && (!move || only.Sum(r => (long)r.place.Length) * 2 > rows.Sum(r => (long)r.place.Length))) continue;
                try
                {
                    foreach (var (name, place) in only)
                    {
                        var data = Squeeze(Get(name, readers));
                        to.Put(name, _key == null ? data : Seal(_key, data), place.Size);
                    }
                }
                catch (InvalidDataException) { continue; } // a broken piece: leave the pack as it is
                foreach (var (name, _) in rows) times[name]--;
                gone.Add(pack);
            }
            to.Close();
        }
        readers.Dispose();
        foreach (var pack in gone)
        {
            foreach (var places in _pieces.Values) places.RemoveAll(p => p.Pack == pack);
            File.Delete(pack);
        }
        foreach (var name in _pieces.Where(p => p.Value.Count == 0).Select(p => p.Key).ToList()) _pieces.Remove(name);
    }
}

/// <summary>
/// The password on a server's backups. It locks a random key; that key locks the backups. This PC keeps the key (only
/// this Windows account can read it), so backups go on by themselves; anywhere else the password is needed. A new
/// password locks the same key again, so older backups open with it too.
/// </summary>
public static class BackupLock
{
    const string FileName = "lock.json";
    const int Rounds = 600_000;
    sealed record Lock(string Salt, int Rounds, string Key);

    static string At(string id) => System.IO.Path.Combine(Paths.Root, "backup-keys", $"{id}.key");

    /// <summary>This PC's key for the server's locked backups, or null.</summary>
    public static byte[]? Key(string id)
    {
        try { return File.Exists(At(id)) ? PcSecret.Read(At(id)) : null; }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }

    static byte[] Wrap(string password, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(password.Normalize(), salt, rounds, HashAlgorithmName.SHA256, 32);

    public static void Set(string id, string dir, string? password)
    {
        if (password is not { Length: >= 8 }) throw new InvalidOperationException("Use at least 8 characters.");
        var key = Key(id);
        if (key == null && File.Exists(System.IO.Path.Combine(dir, FileName))) // this PC lost its key: the password may still open it
            try { key = Open(dir, password); }
            catch (InvalidOperationException) // never replace the only way into the older ones
            {
                Files.Move(System.IO.Path.Combine(dir, FileName), System.IO.Path.Combine(dir, $"lock-{DateTime.Now:yyyyMMdd-HHmmss}.json"));
            }
        key ??= RandomNumberGenerator.GetBytes(32);
        PcSecret.Write(At(id), key);
        var salt = RandomNumberGenerator.GetBytes(16);
        var all = new byte[12 + 32 + 16];
        RandomNumberGenerator.Fill(all.AsSpan(0, 12));
        using (var aes = new AesGcm(Wrap(password, salt, Rounds), 16)) aes.Encrypt(all.AsSpan(0, 12), key, all.AsSpan(12, 32), all.AsSpan(44));
        Directory.CreateDirectory(dir);
        Core.Json.Write(System.IO.Path.Combine(dir, FileName), new Lock(Convert.ToBase64String(salt), Rounds, Convert.ToBase64String(all)));
    }

    /// <summary>Opens a backup folder from anywhere with its password.</summary>
    public static byte[] Open(string dir, string? password)
    {
        foreach (var file in Directory.GetFiles(dir, "lock*.json"))
            try
            {
                if (Core.Json.Read<Lock>(file) is not { Rounds: > 0 and <= 10_000_000 } l) continue;
                var all = Convert.FromBase64String(l.Key);
                if (all.Length != 60) continue;
                var key = new byte[32];
                using var aes = new AesGcm(Wrap(password ?? "", Convert.FromBase64String(l.Salt), l.Rounds), 16);
                aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(12, 32), all.AsSpan(44), key);
                return key;
            }
            catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { }
        throw new InvalidOperationException("That password doesn't open these backups.");
    }

    /// <summary>The copy elsewhere needs the locked key too, or the password would open nothing there.</summary>
    internal static void Bring(string from, string to)
    {
        foreach (var file in Directory.Exists(from) ? Directory.GetFiles(from, "lock*.json") : [])
            File.Copy(file, System.IO.Path.Combine(to, System.IO.Path.GetFileName(file)), true);
    }
}

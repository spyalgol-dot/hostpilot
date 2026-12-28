using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// One value in Minecraft's own data format (NBT). It comes in two spellings: binary in save files, and text in the
/// console ("SNBT", like {id: "minecraft:stone", count: 3}). Numbers keep their type, so writing a value back never
/// turns a short into an int, which the game would refuse or read as something else.
/// </summary>
public sealed class Nbt
{
    public enum Kind : byte { Byte = 1, Short, Int, Long, Float, Double, Bytes, Text, List, Map, Ints, Longs }

    public Kind Type { get; private init; }
    public long Whole { get; private init; }
    public double Real { get; private init; }
    public string Text { get; private init; } = "";
    public List<Nbt> Items { get; } = [];
    readonly List<KeyValuePair<string, Nbt>> _map = [];
    /// <summary>The text was shortened by the server ("&lt;...&gt;"), so this can be shown but not written back.</summary>
    public bool Cut { get; private set; }

    public IReadOnlyList<KeyValuePair<string, Nbt>> Entries => _map;

    public static Nbt Map(params (string key, Nbt? value)[] entries)
    {
        var m = new Nbt { Type = Kind.Map };
        foreach (var (k, v) in entries) if (v != null) m.Set(k, v);
        return m;
    }
    public static Nbt List(IEnumerable<Nbt>? items = null) { var l = new Nbt { Type = Kind.List }; l.Items.AddRange(items ?? []); return l; }
    public static Nbt Str(string s) => new() { Type = Kind.Text, Text = s };
    public static Nbt Num(Kind kind, long v) => new() { Type = kind, Whole = v, Real = v };
    public static Nbt Num(Kind kind, double v) => new() { Type = kind, Real = v, Whole = double.IsFinite(v) ? (long)Math.Clamp(v, long.MinValue, long.MaxValue) : 0 };
    public static Nbt Int(int v) => Num(Kind.Int, (long)v);

    public Nbt? this[string key]
    {
        get { foreach (var (k, v) in _map) if (k == key) return v; return null; }
    }

    public void Set(string key, Nbt value)
    {
        for (var i = 0; i < _map.Count; i++)
            if (_map[i].Key == key) { _map[i] = new(key, value); return; }
        _map.Add(new(key, value));
    }

    public void Remove(string key) => _map.RemoveAll(e => e.Key == key);

    public bool IsNumber => Type is Kind.Byte or Kind.Short or Kind.Int or Kind.Long or Kind.Float or Kind.Double;
    public string? AsText => Type == Kind.Text ? Text : null;
    public double? AsNumber => IsNumber ? Real : null;
    public int? AsInt => IsNumber ? (int)Math.Clamp(Whole, int.MinValue, int.MaxValue) : null;
    /// <summary>Something inside was shortened by the server.</summary>
    public bool IsCut => Cut || Items.Any(i => i.IsCut) || _map.Any(e => e.Value.IsCut);

    // ---------- text ----------

    /// <summary>Reads one value that starts at <paramref name="at"/> and moves past it. Null when there is none there.</summary>
    public static Nbt? Parse(string text, ref int at)
    {
        try
        {
            var p = new Parser(text, at);
            var v = p.Value(0);
            at = p.At;
            return v;
        }
        catch (FormatException) { return null; }
    }

    public static Nbt? Parse(string text)
    {
        var at = 0;
        return Parse(text, ref at) is { } v && string.IsNullOrWhiteSpace(text[at..]) ? v : null;
    }

    sealed class Parser(string s, int at)
    {
        public int At = at;
        const int MaxDepth = 512;

        void Space() { while (At < s.Length && char.IsWhiteSpace(s[At])) At++; }
        char Peek() { Space(); return At < s.Length ? s[At] : throw new FormatException(); }
        void Take(char c) { if (Peek() != c) throw new FormatException(); At++; }

        public Nbt Value(int depth)
        {
            if (depth > MaxDepth) throw new FormatException();
            switch (Peek())
            {
                case '{':
                {
                    At++;
                    var m = new Nbt { Type = Kind.Map };
                    while (Peek() != '}')
                    {
                        if (Shortened()) { m.Cut = true; continue; }
                        var key = Peek() is '"' or '\'' ? Quoted() : Word();
                        Take(':');
                        m._map.Add(new(key, Value(depth + 1)));
                        if (Peek() == ',') At++;
                    }
                    At++;
                    return m;
                }
                case '[':
                {
                    At++;
                    var kind = Kind.List;
                    Space();
                    if (At + 1 < s.Length && s[At + 1] == ';')
                    {
                        kind = s[At] switch { 'B' => Kind.Bytes, 'I' => Kind.Ints, 'L' => Kind.Longs, _ => throw new FormatException() };
                        At += 2;
                    }
                    var l = new Nbt { Type = kind };
                    while (Peek() != ']')
                    {
                        if (Shortened()) { l.Cut = true; continue; }
                        l.Items.Add(Value(depth + 1));
                        if (Peek() == ',') At++;
                    }
                    At++;
                    return l;
                }
                case '"' or '\'': return Str(Quoted());
                default:
                    if (Shortened()) return new Nbt { Type = Kind.Map, Cut = true };
                    return Plain(Word());
            }
        }

        bool Shortened()
        {
            Space();
            if (string.CompareOrdinal(s, At, "<...>", 0, 5) != 0) return false;
            At += 5;
            if (At < s.Length && Peek() == ',') At++;
            return true;
        }

        string Quoted()
        {
            var q = s[At++];
            var b = new StringBuilder();
            while (true)
            {
                if (At >= s.Length) throw new FormatException();
                var c = s[At++];
                if (c == q) return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                if (At >= s.Length) throw new FormatException();
                c = s[At++];
                switch (c)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 's': b.Append(' '); break;
                    case 'x' or 'u' or 'U':
                        var n = c == 'x' ? 2 : c == 'u' ? 4 : 8;
                        if (At + n > s.Length || !int.TryParse(s.AsSpan(At, n), NumberStyles.HexNumber, null, out var code) || code > 0x10FFFF) throw new FormatException();
                        if (n == 8 && code > 0xFFFF) b.Append(char.ConvertFromUtf32(code)); else b.Append((char)code);
                        At += n;
                        break;
                    default: b.Append(c); break;
                }
            }
        }

        string Word()
        {
            Space();
            var from = At;
            while (At < s.Length && (char.IsAsciiLetterOrDigit(s[At]) || s[At] is '_' or '-' or '.' or '+')) At++;
            return At > from ? s[from..At] : throw new FormatException();
        }

        static Nbt Plain(string w)
        {
            if (w is "true" or "false") return Num(Kind.Byte, w == "true" ? 1 : 0L);
            var last = char.ToLowerInvariant(w[^1]);
            var body = w[..^1];
            var style = NumberStyles.AllowLeadingSign;
            if (last is 'b' or 's' or 'l' && long.TryParse(body, style, CultureInfo.InvariantCulture, out var whole))
                return Num(last switch { 'b' => Kind.Byte, 's' => Kind.Short, _ => Kind.Long }, whole);
            if (last is 'f' or 'd' && Real(body) is { } real) return Num(last == 'f' ? Kind.Float : Kind.Double, real);
            if (int.TryParse(w, style, CultureInfo.InvariantCulture, out var i)) return Num(Kind.Int, (long)i);
            if (w.Contains('.') && Real(w) is { } d) return Num(Kind.Double, d);
            return Str(w);
        }

        static double? Real(string w) =>
            w.Length > 0 && (char.IsAsciiDigit(w[^1]) || w[^1] == '.')
            && double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public override string ToString() { var b = new StringBuilder(); Write(b); return b.ToString(); }

    void Write(StringBuilder b)
    {
        string R(string format) => Real.ToString(format, CultureInfo.InvariantCulture);
        switch (Type)
        {
            case Kind.Byte: b.Append(Whole).Append('b'); break;
            case Kind.Short: b.Append(Whole).Append('s'); break;
            case Kind.Int: b.Append(Whole); break;
            case Kind.Long: b.Append(Whole).Append('L'); break;
            case Kind.Float: b.Append(((float)Real).ToString("R", CultureInfo.InvariantCulture)).Append('f'); break;
            case Kind.Double: b.Append(R("R")).Append('d'); break;
            case Kind.Text: Quote(b, Text); break;
            case Kind.Map:
                b.Append('{');
                for (var i = 0; i < _map.Count; i++)
                {
                    if (i > 0) b.Append(',');
                    Key(b, _map[i].Key);
                    b.Append(':');
                    _map[i].Value.Write(b);
                }
                b.Append('}');
                break;
            default:
                b.Append(Type switch { Kind.Bytes => "[B;", Kind.Ints => "[I;", Kind.Longs => "[L;", _ => "[" });
                for (var i = 0; i < Items.Count; i++)
                {
                    if (i > 0) b.Append(',');
                    Items[i].Write(b);
                }
                b.Append(']');
                break;
        }
    }

    public static string KeyText(string key) { var b = new StringBuilder(); Key(b, key); return b.ToString(); }

    static void Key(StringBuilder b, string key)
    {
        if (key.Length > 0 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) b.Append(key);
        else Quote(b, key);
    }

    static void Quote(StringBuilder b, string s)
    {
        b.Append('"');
        foreach (var c in s)
        {
            if (c is '"' or '\\') b.Append('\\').Append(c);
            // A console command is one line. Only game versions that can hold a line break in a text (1.21.5 and up) write one.
            else if (c == '\n') b.Append("\\n");
            else if (c == '\r') b.Append("\\r");
            else b.Append(c);
        }
        b.Append('"');
    }

    // ---------- as JSON ----------

    /// <summary>The same value for things that speak JSON; the number types are lost.</summary>
    public JsonNode? ToJson()
    {
        switch (Type)
        {
            case Kind.Text: return JsonValue.Create(Text);
            case Kind.Map:
                var o = new JsonObject();
                foreach (var (k, v) in _map) o[k] = v.ToJson();
                return o;
            case Kind.Float or Kind.Double: return JsonValue.Create(double.IsFinite(Real) ? Type == Kind.Float ? Math.Round(Real, 6) : Real : 0);
            case Kind.Byte or Kind.Short or Kind.Int or Kind.Long: return JsonValue.Create(Whole);
            default:
                var a = new JsonArray();
                foreach (var i in Items) a.Add(i.ToJson());
                return a;
        }
    }

    public static Nbt? FromJson(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o:
                var m = new Nbt { Type = Kind.Map };
                foreach (var (k, v) in o) if (FromJson(v) is { } x) m._map.Add(new(k, x));
                return m;
            case JsonArray a: return List(a.Select(FromJson).OfType<Nbt>());
            case JsonValue v when v.TryGetValue(out string? s): return Str(s);
            case JsonValue v when v.TryGetValue(out bool b): return Num(Kind.Byte, b ? 1 : 0L);
            case JsonValue v when v.TryGetValue(out long l): return Num(l is >= int.MinValue and <= int.MaxValue ? Kind.Int : Kind.Long, l);
            case JsonValue v when v.TryGetValue(out int i): return Num(Kind.Int, i); // a number made in code only gives its own kind
            case JsonValue v when v.TryGetValue(out double d): return Num(Kind.Double, d);
            default: return null;
        }
    }

    // ---------- files ----------

    const int MaxFile = 64 << 20;

    /// <summary>A whole gzip-packed NBT file, like a player's. Throws InvalidDataException when it isn't one.</summary>
    public static Nbt ReadFile(string path)
    {
        using var f = File.OpenRead(path);
        using var gz = new GZipStream(f, CompressionMode.Decompress);
        using var all = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = gz.Read(buffer)) > 0;)
        {
            if (all.Length + n > MaxFile) throw new InvalidDataException("That file is too big to be a player's.");
            all.Write(buffer, 0, n);
        }
        var r = new Reader(all.ToArray());
        if (r.Byte() != 10) throw new InvalidDataException("Not a Minecraft data file.");
        r.Text();
        return r.Value(Kind.Map, 0);
    }

    public byte[] ToFile()
    {
        using var all = new MemoryStream();
        using (var gz = new GZipStream(all, CompressionLevel.Optimal, true)) gz.Write(ToPlain());
        return all.ToArray();
    }

    /// <summary>The same without gzip, which is how Minecraft keeps its list of servers.</summary>
    public byte[] ToPlain()
    {
        using var all = new MemoryStream();
        all.WriteByte(10);
        WriteText(all, "");
        Write(all);
        return all.ToArray();
    }

    sealed class Reader(byte[] data)
    {
        int _at;
        ReadOnlySpan<byte> Take(long n)
        {
            if (n < 0 || n > data.Length - _at) throw new InvalidDataException("The file ends too early.");
            _at += (int)n;
            return data.AsSpan(_at - (int)n, (int)n);
        }
        public byte Byte() => Take(1)[0];
        int Int() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        public string Text() => ModifiedUtf8.Read(Take(BinaryPrimitives.ReadUInt16BigEndian(Take(2))));

        public Nbt Value(Kind kind, int depth)
        {
            if (depth > 512) throw new InvalidDataException("Too deep.");
            switch (kind)
            {
                case Kind.Byte: return Num(kind, (long)(sbyte)Byte());
                case Kind.Short: return Num(kind, (long)BinaryPrimitives.ReadInt16BigEndian(Take(2)));
                case Kind.Int: return Num(kind, (long)Int());
                case Kind.Long: return Num(kind, BinaryPrimitives.ReadInt64BigEndian(Take(8)));
                case Kind.Float: return Num(kind, (double)BinaryPrimitives.ReadSingleBigEndian(Take(4)));
                case Kind.Double: return Num(kind, BinaryPrimitives.ReadDoubleBigEndian(Take(8)));
                case Kind.Text: return Str(Text());
                case Kind.Map:
                    var m = new Nbt { Type = Kind.Map };
                    for (byte t; (t = Byte()) != 0;)
                    {
                        var key = Text();
                        m._map.Add(new(key, Value((Kind)t, depth + 1)));
                    }
                    return m;
                case Kind.List or Kind.Bytes or Kind.Ints or Kind.Longs:
                    var of = kind switch { Kind.Bytes => Kind.Byte, Kind.Ints => Kind.Int, Kind.Longs => Kind.Long, _ => (Kind)Byte() };
                    var count = Int();
                    var l = new Nbt { Type = kind };
                    if (count <= 0) return l;
                    if (count > data.Length - _at) throw new InvalidDataException("The file ends too early.");
                    for (var i = 0; i < count; i++) l.Items.Add(Value(of, depth + 1));
                    return l;
                default: throw new InvalidDataException("Unknown kind of value.");
            }
        }
    }

    static void WriteText(Stream to, string s)
    {
        var bytes = ModifiedUtf8.Write(s);
        if (bytes.Length > ushort.MaxValue) throw new InvalidDataException("A text is too long.");
        Span<byte> size = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)bytes.Length);
        to.Write(size);
        to.Write(bytes);
    }

    void Write(Stream to)
    {
        Span<byte> b = stackalloc byte[8];
        switch (Type)
        {
            case Kind.Byte: to.WriteByte((byte)Whole); break;
            case Kind.Short: BinaryPrimitives.WriteInt16BigEndian(b, (short)Whole); to.Write(b[..2]); break;
            case Kind.Int: BinaryPrimitives.WriteInt32BigEndian(b, (int)Whole); to.Write(b[..4]); break;
            case Kind.Long: BinaryPrimitives.WriteInt64BigEndian(b, Whole); to.Write(b); break;
            case Kind.Float: BinaryPrimitives.WriteSingleBigEndian(b, (float)Real); to.Write(b[..4]); break;
            case Kind.Double: BinaryPrimitives.WriteDoubleBigEndian(b, Real); to.Write(b); break;
            case Kind.Text: WriteText(to, Text); break;
            case Kind.Map:
                foreach (var (k, v) in _map)
                {
                    to.WriteByte((byte)v.Type);
                    WriteText(to, k);
                    v.Write(to);
                }
                to.WriteByte(0);
                break;
            default:
                if (Type == Kind.List)
                {
                    var of = Items.Count == 0 ? (byte)0 : (byte)Items[0].Type;
                    if (Items.Any(i => (byte)i.Type != of)) throw new InvalidDataException("A list holds different kinds of values.");
                    to.WriteByte(of);
                }
                BinaryPrimitives.WriteInt32BigEndian(b, Items.Count);
                to.Write(b[..4]);
                foreach (var i in Items) i.Write(to);
                break;
        }
    }

    /// <summary>Java's spelling of text in files: emoji are two three-byte halves, and a zero is two bytes.</summary>
    static class ModifiedUtf8
    {
        public static string Read(ReadOnlySpan<byte> b)
        {
            if (!b.ContainsAnyInRange((byte)0x80, (byte)0xFF)) return Encoding.ASCII.GetString(b);
            var s = new StringBuilder(b.Length);
            for (var i = 0; i < b.Length;)
            {
                int c = b[i];
                if (c < 0x80) { s.Append((char)c); i++; }
                else if ((c & 0xE0) == 0xC0 && i + 1 < b.Length) { s.Append((char)((c & 0x1F) << 6 | b[i + 1] & 0x3F)); i += 2; }
                else if ((c & 0xF0) == 0xE0 && i + 2 < b.Length) { s.Append((char)((c & 0x0F) << 12 | (b[i + 1] & 0x3F) << 6 | b[i + 2] & 0x3F)); i += 3; }
                else throw new InvalidDataException("Damaged text.");
            }
            return s.ToString();
        }

        public static byte[] Write(string s)
        {
            var b = new List<byte>(s.Length);
            foreach (var c in s)
                if (c is >= '\u0001' and <= '\u007f') b.Add((byte)c);
                else if (c <= 0x7FF) { b.Add((byte)(0xC0 | c >> 6)); b.Add((byte)(0x80 | c & 0x3F)); }
                else { b.Add((byte)(0xE0 | c >> 12)); b.Add((byte)(0x80 | c >> 6 & 0x3F)); b.Add((byte)(0x80 | c & 0x3F)); }
            return [.. b];
        }
    }
}

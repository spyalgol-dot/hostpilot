using System.Globalization;
using System.Text;

namespace HostPilot.Core;

/// <summary>
/// server.properties that keeps comments, order and unknown keys untouched.
/// Escaping follows java.util.Properties so Minecraft reads back exactly what we wrote.
/// </summary>
public sealed class PropertiesFile
{
    readonly List<string> _lines;
    readonly string _newline;

    PropertiesFile(List<string> lines, string newline)
    {
        _lines = lines;
        _newline = newline;
    }

    public static PropertiesFile Parse(string text)
    {
        var newline = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : Environment.NewLine;
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new PropertiesFile(lines, newline);
    }

    public static PropertiesFile Load(string path) => Parse(File.Exists(path) ? File.ReadAllText(path) : "");

    public void Save(string path) => Files.WriteAtomic(path, ToText());

    public string ToText() => string.Join(_newline, _lines) + _newline;

    public Dictionary<string, string> All()
    {
        var all = new Dictionary<string, string>();
        foreach (var line in _lines)
            if (TrySplit(line, out var key, out var raw)) all[key] = Unescape(raw);
        return all;
    }

    public string? Get(string key) => All().GetValueOrDefault(key);

    public int GetInt(string key, int fallback) =>
        int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public void Set(string key, string value)
    {
        var line = Escape(key, true) + "=" + Escape(value, false);
        // Of a key that's there twice (edited by hand) Minecraft goes by the last, so only one is left.
        var last = _lines.FindLastIndex(l => TrySplit(l, out var k, out _) && k == key);
        if (last < 0) { _lines.Add(line); return; }
        _lines[last] = line;
        for (var i = last - 1; i >= 0; i--)
            if (TrySplit(_lines[i], out var k, out _) && k == key) _lines.RemoveAt(i);
    }

    static bool TrySplit(string line, out string key, out string raw)
    {
        key = raw = "";
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] is '#' or '!') return false;
        for (var i = 0; i < t.Length; i++)
        {
            var c = t[i];
            if (c == '\\') { i++; continue; }
            if (c is '=' or ':' || char.IsWhiteSpace(c))
            {
                key = Unescape(t[..i]);
                var rest = t[(i + 1)..];
                if (char.IsWhiteSpace(c))
                {
                    rest = rest.TrimStart();
                    if (rest.Length > 0 && rest[0] is '=' or ':') rest = rest[1..];
                }
                raw = rest.TrimStart();
                return true;
            }
        }
        key = Unescape(t);
        return true;
    }

    static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c != '\\' || i == s.Length - 1) { sb.Append(c); continue; }
            c = s[++i];
            switch (c)
            {
                case 't': sb.Append('\t'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 'f': sb.Append('\f'); break;
                case 'u' when i + 4 < s.Length &&
                              int.TryParse(s.AsSpan(i + 1, 4), NumberStyles.HexNumber, null, out var code):
                    sb.Append((char)code);
                    i += 4;
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    static string Escape(string s, bool isKey)
    {
        var sb = new StringBuilder(s.Length + 8);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '\t': sb.Append(@"\t"); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\f': sb.Append(@"\f"); break;
                case '=' or ':' or '#' or '!': sb.Append('\\').Append(c); break;
                case ' ' when isKey || i == 0: sb.Append(@"\ "); break;
                default:
                    if (c < 0x20 || c > 0x7e) sb.Append($"\\u{(int)c:X4}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }
}

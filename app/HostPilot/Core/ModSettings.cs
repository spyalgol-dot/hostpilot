using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// The settings files mods and plugins keep (properties, TOML, YAML, HOCON and JSON), read as a list of switches, numbers
/// and texts with the maker's own explanation beside each. A change replaces that one value in the file and nothing else,
/// and it's only saved when the file reads back with every other setting exactly as it was. The version before is kept.
/// </summary>
public static partial class ModSettings
{
    /// <param name="Kind">"switch", "whole", "number" or "text".</param>
    /// <param name="Path">The sections it's under, then its name.</param>
    /// <param name="Options">What the file says are the only values it takes.</param>
    public sealed record Setting(int Id, string[] Path, string Kind, string Value, string? About, double? Min = null, double? Max = null, string[]? Options = null, bool Secret = false)
    {
        internal int At { get; init; }
        internal int Length { get; init; }
        /// <summary>The value as it stands in the file, quotes included.</summary>
        internal string Raw { get; init; } = "";
    }

    public sealed record SettingsFile(string Path, string Name, string? Mod, bool CanUndo);
    public sealed record Form(string Path, string Stamp, List<Setting> Settings, bool CanUndo);

    static readonly string[] Types = [".properties", ".toml", ".yml", ".yaml", ".json", ".json5", ".jsonc", ".conf"];
    /// <summary>Folders with translations, players' data and downloads, where nothing is a setting.</summary>
    static readonly HashSet<string> NotSettings = new(StringComparer.OrdinalIgnoreCase)
        { "lang", "langs", "language", "languages", "locale", "locales", "translations", "messages", "userdata", "players", "playerdata", "data", "database", "cache", "backups", "backup", "logs", "libs", "libraries", "web", "schematics", "structures", "worlds", "maps", ".paper-remapped", "update", "crash-reports" };
    static readonly string[] ServersOwn = ["bukkit.yml", "spigot.yml", "purpur.yml", "commands.yml"];
    const int Largest = 512 * 1024;

    // ---------- which files ----------

    public static List<SettingsFile> List(ServerInstance s)
    {
        var found = new List<SettingsFile>();
        if (!s.IsMinecraft || ServerTypes.AddonDir(s.Config) is not { } addons) return found;
        void Add(string full, string? mod)
        {
            var rel = Path.GetRelativePath(s.Dir, full).Replace('\\', '/');
            if (Types.Contains(Path.GetExtension(full).ToLowerInvariant()) && new FileInfo(full).Length is > 0 and <= Largest)
                found.Add(new(rel, Path.GetFileName(full), mod, File.Exists(Kept(s, rel))));
        }
        void Walk(string dir, string? mod, int deeper)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir)) Add(f, mod);
            if (deeper > 0)
                foreach (var d in Directory.GetDirectories(dir).Where(d => !NotSettings.Contains(Path.GetFileName(d)))) Walk(d, mod ?? Path.GetFileName(d), deeper - 1);
        }
        foreach (var f in ServersOwn.Select(f => Path.Combine(s.Dir, f)).Where(File.Exists)) Add(f, "The server itself");
        if (addons == "plugins")
        {
            foreach (var f in new[] { "paper-global.yml", "paper-world-defaults.yml" }.Select(f => Path.Combine(s.Dir, "config", f)).Where(File.Exists)) Add(f, "The server itself");
            foreach (var d in Directory.Exists(Path.Combine(s.Dir, "plugins")) ? Directory.GetDirectories(Path.Combine(s.Dir, "plugins")) : [])
                if (!NotSettings.Contains(Path.GetFileName(d)) && Path.GetFileName(d) != "bStats") Walk(d, Path.GetFileName(d), 1);
        }
        else
        {
            Walk(Path.Combine(s.Dir, "config"), null, 2);
            // NeoForge and Forge keep some settings with the world.
            Walk(Path.Combine(s.Dir, s.Props().Get("level-name") is { Length: > 0 } w ? w : "world", "serverconfig"), null, 1);
        }
        return found.Take(600).OrderBy(f => f.Mod ?? f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Only a file that's in the list: never a path someone made up.</summary>
    static string Full(ServerInstance s, string file) =>
        List(s).Any(f => f.Path == file) ? Path.Combine(s.Dir, file) : throw new InvalidOperationException("That settings file isn't there any more.");

    static string Kept(ServerInstance s, string file) =>
        Path.Combine(s.Dir, ".hostpilot", "settings-before", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file)))[..24]);

    static string Stamp(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    // ---------- reading and saving ----------

    public static Form Open(ServerInstance s, string file)
    {
        var text = Text(Full(s, file));
        return new(file, Stamp(text), Read(text, Path.GetExtension(file)), File.Exists(Kept(s, file)));
    }

    static string Text(string path) => File.ReadAllText(path) is var text && !text.Contains('\uFFFD') ? text
        : throw new InvalidOperationException("This file is written in an older way of storing letters that HostPilot would damage. Change it in the file itself.");

    /// <summary>Saves the changed values. The server has to be off: many mods write their file again as they close.</summary>
    public static int Save(ServerInstance s, string file, string stamp, Dictionary<int, string> changes)
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first: many mods write their settings again as they close.");
        var full = Full(s, file);
        var text = Text(full);
        if (Stamp(text) != stamp) throw new InvalidOperationException("The file changed meanwhile. Open it again.");
        var next = Change(text, Path.GetExtension(file), changes);
        if (next == text) return 0;
        Keep(s, file, text);
        Files.WriteAtomic(full, next);
        return changes.Count;
    }

    static void Keep(ServerInstance s, string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Kept(s, file))!);
        File.WriteAllText(Kept(s, file), text, new UTF8Encoding(false));
    }

    /// <summary>Puts back the version from before the last save, and keeps the present one, so pressing it again undoes the undo.</summary>
    public static void Undo(ServerInstance s, string file)
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        var full = Full(s, file);
        if (!File.Exists(Kept(s, file))) throw new InvalidOperationException("There's no earlier version of this file.");
        var (now, before) = (File.ReadAllText(full), File.ReadAllText(Kept(s, file)));
        Keep(s, file, now);
        Files.WriteAtomic(full, before);
    }

    internal static string Change(string text, string type, Dictionary<int, string> changes)
    {
        var before = Read(text, type);
        var next = new StringBuilder(text);
        foreach (var c in changes.OrderByDescending(c => c.Key)) // from the end, so earlier places stay right
        {
            var x = before.ElementAtOrDefault(c.Key) ?? throw new InvalidOperationException("That setting isn't there any more.");
            var raw = Write(x, Checked(x, c.Value), type);
            next.Remove(x.At, x.Length).Insert(x.At, raw);
        }
        var after = Read(next.ToString(), type);
        // Whatever the file's makers thought of: if anything else moved, nothing is saved.
        if (after.Count != before.Count || before.Any(b => !after[b.Id].Path.SequenceEqual(b.Path) || after[b.Id].Kind != b.Kind && !changes.ContainsKey(b.Id)
                || after[b.Id].Value != (changes.TryGetValue(b.Id, out var v) ? Checked(b, v) : b.Value)))
            throw new InvalidOperationException("HostPilot can't write that value into this file safely. Change it in the file itself.");
        return next.ToString();
    }

    static string Checked(Setting x, string value)
    {
        var name = x.Path[^1];
        if (x.Kind != "text") value = value.Trim();
        switch (x.Kind)
        {
            case "switch":
                return value is "true" or "false" ? value : throw new InvalidOperationException($"{name} is on or off.");
            case "whole" when !WholeNumber().IsMatch(value):
                throw new InvalidOperationException($"{name} has to be a whole number.");
            case "number" when !Number().IsMatch(value):
                throw new InvalidOperationException($"{name} has to be a number.");
            case "whole" or "number":
                var n = double.Parse(value, CultureInfo.InvariantCulture);
                if (n < x.Min || n > x.Max) throw new InvalidOperationException($"{name} has to be {(x.Min, x.Max) switch { ({ } a, { } b) => $"between {a} and {b}", ({ } a, _) => $"{a} or more", (_, var b) => $"{b} or less" }}.");
                return value;
            default:
                if (value.Length > 4000 || value.Any(char.IsControl)) throw new InvalidOperationException($"{name} has to be one line of text.");
                if (x.Options is { } options && !options.Contains(value)) throw new InvalidOperationException($"{name} takes one of these: {string.Join(", ", options)}.");
                return value;
        }
    }

    [GeneratedRegex(@"^[+-]?\d{1,18}$")] private static partial Regex WholeNumber();
    [GeneratedRegex(@"^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$")] private static partial Regex Number();

    /// <summary>The value as this kind of file wants it, in the quotes it had.</summary>
    static string Write(Setting x, string value, string type)
    {
        if (type == ".properties") return Escaped(value);
        if (x.Kind != "text") return value;
        var quote = x.Raw.Length > 0 && x.Raw[0] is '"' or '\'' ? x.Raw[0] : '\0';
        if (quote == '\0' && type is ".yml" or ".yaml" && PlainYaml().IsMatch(value) && !Special().IsMatch(value)) return value;
        if (quote == '\0' && type == ".conf" && Regex.IsMatch(value, @"^[A-Za-z][\w\-]*$") && !Special().IsMatch(value)) return value;
        if (quote == '\'' && type is ".yml" or ".yaml") return $"'{value.Replace("'", "''")}'";
        if (quote == '\'' && type == ".toml" && !value.Contains('\'')) return $"'{value}'";
        if (quote == '\'' && type is ".json" or ".json5" or ".jsonc") return $"'{value.Replace("\\", "\\\\").Replace("'", "\\'")}'";
        return $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
    }

    /// <summary>Text that YAML reads as itself without quotes.</summary>
    [GeneratedRegex(@"^[\p{L}_/][\p{L}\p{N}_/.\- ]*(?<! )$")] private static partial Regex PlainYaml();
    [GeneratedRegex(@"^(true|false|yes|no|on|off|null|y|n|~)$", RegexOptions.IgnoreCase)] private static partial Regex Special();

    static string Escaped(string value)
    {
        var p = PropertiesFile.Parse("");
        p.Set("k", value);
        return p.ToText().TrimEnd('\r', '\n')[2..];
    }

    // ---------- the five kinds of file ----------

    internal static List<Setting> Read(string text, string type)
    {
        var found = new List<Setting>();
        switch (type.ToLowerInvariant())
        {
            case ".properties": Lines(text, found, type); break;
            case ".toml": Lines(text, found, type); break;
            case ".yml" or ".yaml": Yaml(text, found); break;
            case ".json" or ".json5" or ".jsonc": new Braces(text, found, false).Read(); break;
            case ".conf": new Braces(text, found, true).Read(); break;
        }
        return found;
    }

    static void Add(List<Setting> found, IEnumerable<string> path, string raw, int at, List<string> comments, string type)
    {
        var all = path.ToArray();
        var properties = type == ".properties";
        var quoted = !properties && raw.Length >= 2 && raw[0] is '"' or '\'';
        var value = properties ? PropertiesFile.Parse("k=" + raw).Get("k") ?? "" : quoted ? Unquoted(raw, type) : raw;
        var kind = (!quoted || properties) switch
        {
            true when value is "true" or "false" => "switch",
            true when WholeNumber().IsMatch(value) => "whole",
            true when Number().IsMatch(value) => "number",
            _ => "text",
        };
        // Dates, odd numbers, "yes" and "null" mean something else once they're in quotes, and text over several lines has no box here.
        if (kind == "text" && (!quoted && !properties && (type is ".toml" or ".json" || Special().IsMatch(value)) || value.Any(char.IsControl))) { comments.Clear(); return; }
        double? min = null, max = null;
        string[]? options = null;
        var about = new List<string>();
        foreach (var c in comments)
        {
            // NeoForge and Forge write what a setting takes under its explanation.
            if (RangeLine().Match(c) is { Success: true } r && kind is "whole" or "number")
            {
                if (r.Groups["min"].Success) min = Parse(r.Groups["min"].Value);
                if (r.Groups["max"].Success) max = Parse(r.Groups["max"].Value);
                if (r.Groups["above"].Success) min = Parse(r.Groups["above"].Value);
                if (r.Groups["below"].Success) max = Parse(r.Groups["below"].Value);
            }
            else if (AllowedLine().Match(c) is { Success: true } a && kind == "text")
            {
                var list = a.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (list.Contains(value)) options = list;
                else about.Add(c);
            }
            else if (!DefaultLine().IsMatch(c)) about.Add(c);
        }
        // A value the file already has can't be against its own rules.
        if (kind is "whole" or "number" && Parse(value) is var now && (now < min || now > max)) (min, max) = (null, null);
        var said = string.Join(" ", about.Select(c => c.Trim(' ', '#', '*', '-', '=', '/')).Where(c => c.Length > 0));
        found.Add(new(found.Count, all, kind, value, said.Length == 0 ? null : said.Length > 400 ? said[..400].TrimEnd() + "…" : said, min, max, options, kind == "text" && SecretName().IsMatch(all[^1]))
            { At = at, Length = raw.Length, Raw = raw });
        comments.Clear();
    }

    static double Parse(string n) => double.Parse(n, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\s*Range:\s*(?:(?<min>-?[\d.]+(?:E-?\d+)?)\s*~\s*(?<max>-?[\d.]+(?:E-?\d+)?)|>=?\s*(?<above>-?[\d.]+)|<=?\s*(?<below>-?[\d.]+))\s*$")] private static partial Regex RangeLine();
    [GeneratedRegex(@"^\s*Allowed Values:\s*(.+)$")] private static partial Regex AllowedLine();
    [GeneratedRegex(@"^\s*Default:", RegexOptions.IgnoreCase)] private static partial Regex DefaultLine();
    [GeneratedRegex(@"password|passwd|secret|token|api.?key|webhook", RegexOptions.IgnoreCase)] private static partial Regex SecretName();

    static string Unquoted(string raw, string type)
    {
        var inside = raw[1..^1];
        if (raw[0] == '\'' && type == ".toml") return inside;
        if (raw[0] == '\'' && type == ".yml") return inside.Replace("''", "'");
        if (!inside.Contains('\\')) return inside;
        var s = new StringBuilder();
        for (var i = 0; i < inside.Length; i++)
        {
            if (inside[i] != '\\' || i + 1 == inside.Length) { s.Append(inside[i]); continue; }
            var c = inside[++i];
            if (c == 'u' && i + 4 < inside.Length && int.TryParse(inside.AsSpan(i + 1, 4), NumberStyles.HexNumber, null, out var u)) { s.Append((char)u); i += 4; }
            else s.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => c });
        }
        return s.ToString();
    }

    /// <summary>Each line with where it starts, without its line end.</summary>
    static IEnumerable<(int at, string line)> LinesOf(string text)
    {
        for (var at = 0; at < text.Length;)
        {
            var end = text.IndexOf('\n', at);
            if (end < 0) end = text.Length;
            yield return (at, text[at..end].TrimEnd('\r'));
            at = end + 1;
        }
    }

    /// <summary>How long the value is that a line's rest starts with, before a comment. -1: not one plain value on one line.</summary>
    static int ValueLength(string rest, char comment = '#')
    {
        if (rest.Length == 0) return 0;
        if (rest[0] is '"' or '\'')
        {
            if (rest.StartsWith("\"\"\"", StringComparison.Ordinal) || rest.StartsWith("'''", StringComparison.Ordinal)) return -1;
            for (var i = 1; i < rest.Length; i++)
            {
                if (rest[i] == '\\' && rest[0] == '"') { i++; continue; }
                if (rest[i] != rest[0]) continue;
                if (rest[0] == '\'' && i + 1 < rest.Length && rest[i + 1] == '\'') { i++; continue; } // YAML's way to write a quote
                return rest[(i + 1)..].TrimStart() is "" || rest[(i + 1)..].TrimStart()[0] == comment ? i + 1 : -1;
            }
            return -1;
        }
        if (rest[0] == comment) return 0;
        var at = rest.IndexOf(" " + comment, StringComparison.Ordinal);
        return (at < 0 ? rest : rest[..at]).TrimEnd().Length;
    }

    static void Lines(string text, List<Setting> found, string type)
    {
        var toml = type == ".toml";
        var section = Array.Empty<string>();
        var comments = new List<string>();
        string? until = null; // the end of a value that runs over several lines
        var depth = 0;
        foreach (var (at, line) in LinesOf(text))
        {
            if (until != null) { if (line.Contains(until)) until = null; continue; }
            if (depth > 0) { depth += Depth(line); continue; }
            var t = line.TrimStart();
            if (t.Length == 0) { comments.Clear(); continue; }
            if (t[0] == '#' || !toml && t[0] == '!') { comments.Add(t[1..]); continue; }
            if (toml && t[0] == '[')
            {
                comments.Clear();
                section = t.StartsWith("[[", StringComparison.Ordinal) || t.IndexOf(']') < 0 ? [t.Trim('[', ']', ' ')] : t[1..t.IndexOf(']')].Split('.').Select(p => p.Trim(' ', '"', '\'')).ToArray();
                continue;
            }
            var eq = toml ? line.IndexOf('=') : line.IndexOfAny(['=', ':']);
            if (eq <= 0) { comments.Clear(); continue; }
            var key = line[..eq].Trim().Trim('"', '\'');
            var start = eq + 1;
            while (start < line.Length && line[start] is ' ' or '\t') start++;
            var rest = line[start..];
            if (!toml)
            {
                if (rest.EndsWith('\\') || key.Contains('\\')) { comments.Clear(); continue; } // runs on, or an escaped name
                Add(found, [key], rest, at + start, comments, type);
                continue;
            }
            if (rest.StartsWith("\"\"\"") || rest.StartsWith("'''")) { if (rest.IndexOf(rest[..3], 3, StringComparison.Ordinal) < 0) until = rest[..3]; comments.Clear(); continue; }
            if (rest.Length == 0 || rest[0] is '[' or '{') { depth = Math.Max(0, Depth(rest)); comments.Clear(); continue; }
            if (ValueLength(rest) is > 0 and var n) Add(found, [.. section, key], rest[..n], at + start, comments, type);
            comments.Clear();
        }

        static int Depth(string s)
        {
            var (d, quote) = (0, '\0');
            for (var i = 0; i < s.Length; i++)
            {
                if (quote != '\0') { if (s[i] == '\\' && quote == '"') i++; else if (s[i] == quote) quote = '\0'; continue; }
                if (s[i] is '"' or '\'') quote = s[i];
                else if (s[i] == '#') break;
                else if (s[i] is '[' or '{') d++;
                else if (s[i] is ']' or '}') d--;
            }
            return d;
        }
    }

    [GeneratedRegex("""^("(?:[^"\\]|\\.)*"|'[^']*'|[^\s#'"\[\]{},&*!|>%@`-][^#]*?|-[^\s#][^#]*?)[ \t]*:(?=[ \t]|$)""")] private static partial Regex YamlKey();

    static void Yaml(string text, List<Setting> found)
    {
        var path = new List<(int indent, string key)>();
        var comments = new List<string>();
        var skip = -1; // everything further in than this belongs to a value that isn't one plain setting
        foreach (var (at, line) in LinesOf(text))
        {
            var t = line.TrimStart(' ');
            var indent = line.Length - t.Length;
            if (t.Length == 0) { comments.Clear(); continue; }
            if (skip >= 0 && indent > skip) continue;
            if (t[0] == '#') { comments.Add(t[1..]); continue; }
            skip = -1;
            if (t is "---" or "..." || t[0] == '%') continue;
            if (t[0] == '-' && (t.Length == 1 || t[1] == ' ')) { skip = indent; comments.Clear(); continue; } // a list, and what's in it
            if (YamlKey().Match(t) is not { Success: true } m) { skip = indent; comments.Clear(); continue; }
            while (path.Count > 0 && path[^1].indent >= indent) path.RemoveAt(path.Count - 1);
            var key = m.Groups[1].Value.Trim('"', '\'');
            var start = indent + m.Length;
            while (start < line.Length && line[start] is ' ' or '\t') start++;
            var rest = line[start..];
            if (rest.Length == 0 || rest[0] == '#') { path.Add((indent, key)); comments.Clear(); continue; } // a section, or nothing at all
            // Text over several lines, lists, tables, links to other values: left to the file itself.
            if (rest[0] is '|' or '>' or '[' or '{' or '&' or '*' or '!') { skip = indent; comments.Clear(); continue; }
            if (ValueLength(rest) is > 0 and var n) Add(found, [.. path.Select(p => p.key), key], rest[..n], at + start, comments, ".yml");
            skip = indent; // a plain value can run on over further lines, which then aren't settings
            comments.Clear();
        }
    }

    /// <summary>JSON with comments, and HOCON, which is JSON with the quotes, commas and outer braces left out.</summary>
    sealed class Braces(string text, List<Setting> found, bool hocon)
    {
        int _i;
        string Type => hocon ? ".conf" : ".json";
        readonly List<string> _path = [], _comments = [];

        public void Read()
        {
            try
            {
                Space();
                if (_i < text.Length && text[_i] == '{') { _i++; Members('}'); }
                else if (hocon) Members('\0');
            }
            catch (FormatException) { found.Clear(); } // something it doesn't know: no form rather than a wrong one
        }

        char Now => _i < text.Length ? text[_i] : '\0';

        void Space()
        {
            while (_i < text.Length)
            {
                if (char.IsWhiteSpace(Now) || Now is '\uFEFF') { _i++; continue; }
                if (Now == '#' && hocon || Now == '/' && _i + 1 < text.Length && text[_i + 1] == '/')
                {
                    var end = text.IndexOf('\n', _i);
                    if (end < 0) end = text.Length;
                    _comments.Add(text[_i..end].TrimStart('#', '/').TrimEnd('\r'));
                    _i = end;
                    continue;
                }
                if (Now == '/' && _i + 1 < text.Length && text[_i + 1] == '*')
                {
                    var end = text.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                    if (end < 0) throw new FormatException();
                    _comments.AddRange(text[(_i + 2)..end].Split('\n').Select(l => l.Trim(' ', '*', '\r', '\t')));
                    _i = end + 2;
                    continue;
                }
                return;
            }
        }

        void Members(char close)
        {
            if (_path.Count > 60) throw new FormatException(); // nobody writes settings this deep
            while (true)
            {
                Space();
                if (Now == ',') { _i++; continue; }
                if (Now == close || _i >= text.Length)
                {
                    if (_i >= text.Length && close != '\0') throw new FormatException();
                    _i++;
                    _comments.Clear();
                    return;
                }
                var about = _comments.ToList();
                var key = Key();
                SameLineSpace();
                if (hocon && Now == '+' ) throw new FormatException();
                if (Now is ':' || hocon && Now is '=') _i++;
                else if (!(hocon && Now == '{')) throw new FormatException();
                Space();
                _comments.Clear();
                _path.Add(key);
                Value(about);
                _path.RemoveAt(_path.Count - 1);
            }
        }

        void SameLineSpace() { while (Now is ' ' or '\t') _i++; }

        string Key()
        {
            if (Now is '"' or '\'') return Unquoted(Quoted(), Type);
            var from = _i;
            while (_i < text.Length && !char.IsWhiteSpace(Now) && Now is not (':' or '=' or '{' or '}' or '[' or ']' or ',' or '"' or '\'' or '#')) _i++;
            if (_i == from || hocon && text[from.._i] == "include") throw new FormatException();
            return text[from.._i];
        }

        string Quoted()
        {
            var (from, quote) = (_i, Now);
            if (hocon && text.AsSpan(_i).StartsWith("\"\"\"")) throw new FormatException();
            for (_i++; _i < text.Length && Now != quote; _i++)
                if (Now == '\\') _i++;
                else if (Now == '\n') throw new FormatException();
            if (_i >= text.Length) throw new FormatException();
            _i++;
            return text[from.._i];
        }

        void Value(List<string> about)
        {
            if (Now == '{') { _i++; Members('}'); return; }
            if (Now == '[') { Skip(); return; }
            var from = _i;
            string raw;
            if (Now is '"' or '\'')
            {
                raw = Quoted();
                // HOCON joins what follows on the same line to it.
                var after = _i;
                SameLineSpace();
                if (hocon && _i < text.Length && Now is not ('\r' or '\n' or ',' or '}' or '#' or '/')) { Rest(); return; }
                _i = after;
            }
            else
            {
                Rest();
                raw = text[from.._i].TrimEnd();
                if (raw.Length == 0 || raw.Contains('$') || raw.Contains('"')) return;
                if (raw == "null") return; // nobody can tell what it takes
                if (!hocon && raw is not ("true" or "false") && !Number().IsMatch(raw)) return; // hex, Infinity, NaN
            }
            Add(found, _path, raw, from, about, Type);
        }

        void Rest()
        {
            while (_i < text.Length && Now is not ('\n' or ',' or '}' or ']' or '#') && !(Now == '/' && _i + 1 < text.Length && text[_i + 1] is '/' or '*'))
            {
                // A stand-in like ${other} has a bracket of its own.
                if (Now == '$' && _i + 1 < text.Length && text[_i + 1] == '{') _i = text.IndexOf('}', _i) is var end and > 0 ? end : throw new FormatException();
                _i++;
            }
        }

        void Skip()
        {
            var depth = 0;
            do
            {
                Space();
                if (_i >= text.Length) throw new FormatException();
                if (Now is '"' or '\'') { Quoted(); continue; }
                if (Now is '[' or '{') depth++;
                else if (Now is ']' or '}') depth--;
                _i++;
            } while (depth > 0);
            _comments.Clear();
        }
    }
}

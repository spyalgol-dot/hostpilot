using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HostPilot.Core;

/// <summary>
/// What happened on a Minecraft server, one small line each, in .hostpilot/story/{month}.jsonl: starts, stops, joins,
/// leaves, deaths and advancements. No chat, no places, no addresses. Stays on this PC: backups, copies and shared worlds
/// leave the .hostpilot folder out. A damaged line is skipped, and a file that can't be written never bothers the server.
/// </summary>
public sealed class StoryNotes(string serverDir)
{
    public const string Start = "start", Stop = "stop", Crash = "crash", Join = "join", Leave = "leave", Death = "death", Advancement = "advancement";
    const int MaxText = 200, MaxLine = 1000;
    internal static long MaxFile = 4_000_000; // about 40,000 lines in a month: more than people make, so something is flooding it

    /// <param name="T">When, in UTC.</param>
    /// <param name="Text">A death the way the game worded it, or an advancement's name. Other people wrote parts of it: plain text only.</param>
    /// <param name="By">Who or what did it, for a death.</param>
    /// <param name="Pvp">It was another player.</param>
    /// <param name="Big">A challenge: the rare kind of advancement.</param>
    public sealed record Note(DateTime T, string K, string? Who = null, string? Text = null, string? By = null, bool Pvp = false, bool Big = false);

    static readonly JsonSerializerOptions OneLine = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    readonly string _dir = Path.Combine(serverDir, ".hostpilot", "story");
    /// <summary>What the storyteller made of the chapters. Goes when the notes go.</summary>
    internal string ToldFile => Path.Combine(_dir, "told.json");
    readonly object _gate = new();
    Note? _last;
    bool _up;

    /// <summary>It was already running when HostPilot started: that start is written down already.</summary>
    public void AlreadyUp() => _up = true;

    public void Started(bool write) { lock (_gate) { if (!_up && write) Add(new(DateTime.UtcNow, Start)); _up = true; } }

    /// <summary>Only for a run that got as far as being up: a start that failed is no part of the story.</summary>
    public void Stopped(bool crashed, bool write) { lock (_gate) { if (_up && write) Add(new(DateTime.UtcNow, crashed ? Crash : Stop)); _up = false; } }

    /// <summary>An event from the Link mod, or the same read from the log. Anything but a join, a leave or a death is no note.</summary>
    public void Heard(JsonObject e)
    {
        static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        if (S(e["kind"]) is not { } kind || kind is not (Join or Leave or Death)) return;
        var (killer, mob) = (S(e["killer"]), S(e["mob"]));
        Add(kind == Death ? new(DateTime.UtcNow, kind, S(e["name"]), S(e["text"]), killer ?? mob, killer != null) : new(DateTime.UtcNow, kind, S(e["name"])));
    }

    public void Add(Note note)
    {
        if (note.K is not (Start or Stop or Crash) && !PlayerLines.IsName(note.Who)) return;
        note = note with { T = new DateTime(note.T.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc), Text = Clean(note.Text), By = Clean(note.By) };
        lock (_gate)
        {
            // The mod and the log can both tell about the same thing around the moment the mod connects or goes.
            if (_last is { } l && l with { T = note.T } == note && note.T - l.T < TimeSpan.FromSeconds(3)) return;
            _last = note;
            try
            {
                var file = Path.Combine(_dir, $"{note.T:yyyy-MM}.jsonl");
                var had = new FileInfo(file);
                if (had.Exists && had.Length > MaxFile) return;
                Directory.CreateDirectory(_dir);
                File.AppendAllText(file, (had.Exists && !EndsWell(file) ? "\n" : "") + JsonSerializer.Serialize(note, OneLine) + "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>False after a line that was cut short (the power went out): the next one mustn't be stuck to it.</summary>
    static bool EndsWell(string file)
    {
        using var f = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (f.Length == 0) return true;
        f.Seek(-1, SeekOrigin.End);
        return f.ReadByte() == '\n';
    }

    static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = new string([.. text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)]).Trim();
        return text.Length <= MaxText ? text : text[..MaxText].TrimEnd('\uD800', '\uDBFF') + "…";
    }

    List<string> Months() => Directory.Exists(_dir) ? [.. Directory.GetFiles(_dir, "????-??.jsonl").Order(StringComparer.Ordinal)] : [];

    /// <summary>The notes in a stretch of time (UTC), oldest first.</summary>
    public List<Note> Read(DateTime? from = null, DateTime? to = null)
    {
        var all = new List<Note>();
        lock (_gate)
            foreach (var file in Months())
            {
                var month = Path.GetFileNameWithoutExtension(file);
                if (from is { } f && string.CompareOrdinal(month, $"{f:yyyy-MM}") < 0 || to is { } t && string.CompareOrdinal(month, $"{t:yyyy-MM}") > 0) continue;
                try { all.AddRange(File.ReadLines(file).Select(Parse).OfType<Note>()); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        return [.. all.Where(n => (from == null || n.T >= from) && (to == null || n.T < to)).OrderBy(n => n.T)];
    }

    /// <summary>Null for a line that's damaged, or that HostPilot wouldn't have written.</summary>
    internal static Note? Parse(string line)
    {
        if (line.Length is 0 or > MaxLine) return null;
        try
        {
            if (JsonSerializer.Deserialize<Note>(line, OneLine) is not { } n || n.T.Year < 2020) return null;
            if (n.K is not (Start or Stop or Crash or Join or Leave or Death or Advancement)) return null;
            if (n.K is not (Start or Stop or Crash) && !PlayerLines.IsName(n.Who)) return null;
            return n with { T = n.T.ToUniversalTime(), Text = Clean(n.Text), By = Clean(n.By) };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Forgets everything that was written down.</summary>
    public void Delete()
    {
        lock (_gate)
        {
            _last = null;
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }
    }
}

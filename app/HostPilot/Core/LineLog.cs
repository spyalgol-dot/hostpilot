using System.Text.Json;

namespace HostPilot.Core;

/// <summary>
/// The last 300 chat or command lines of a server, mirrored to a .jsonl file so the history survives HostPilot
/// restarts and updates. Cheap on purpose: one short append per line, and the file is cut back to the last 300
/// lines only when it passes ~1 MB. A damaged line is skipped, never fatal.
/// </summary>
public sealed class LineLog
{
    const int Keep = 300;
    static readonly JsonSerializerOptions OneLine = new(JsonSerializerDefaults.Web);
    readonly string _file;
    readonly LinkedList<ServerInstance.ChatLine> _lines = new();

    public LineLog(string file)
    {
        _file = file;
        if (!File.Exists(file)) return;
        try
        {
            foreach (var l in File.ReadLines(file).TakeLast(Keep))
            {
                try { if (JsonSerializer.Deserialize<ServerInstance.ChatLine>(l, OneLine) is { } c) _lines.AddLast(c); }
                catch (JsonException) { /* half-written last line after a crash: skip it */ }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public List<ServerInstance.ChatLine> All()
    {
        lock (_lines) return [.. _lines];
    }

    public void Add(ServerInstance.ChatLine line)
    {
        lock (_lines)
        {
            _lines.AddLast(line);
            if (_lines.Count > Keep) _lines.RemoveFirst();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.AppendAllText(_file, JsonSerializer.Serialize(line, OneLine) + "\n");
                if (new FileInfo(_file).Length > 1_000_000)
                    Files.WriteAtomic(_file, string.Concat(_lines.Select(l => JsonSerializer.Serialize(l, OneLine) + "\n")));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* history on disk is a nicety; the live chat still works */ }
        }
    }
}

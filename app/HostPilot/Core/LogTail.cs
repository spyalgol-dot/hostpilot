using System.Text;

namespace HostPilot.Core;

/// <summary>
/// Follows logs/latest.log. Reading the file instead of stdout means the console survives an app restart.
/// log4j replaces latest.log on every server start; a changed first line or a shorter file means "new file, start over".
/// </summary>
public sealed class LogTail : IDisposable
{
    readonly string _path;
    readonly Action<List<string>, bool> _onLines;
    readonly CancellationTokenSource _cts = new();
    Decoder _decoder = Encoding.UTF8.GetDecoder();
    readonly StringBuilder _partial = new();
    long _pos;
    byte[] _head = [];
    bool _replaying;

    /// <param name="onLines">Called with new lines; the flag is true for history replayed at the start (not things happening now).</param>
    /// <param name="replayTail">
    /// True when re-attaching to a running server: show the end of its current log as history.
    /// False when starting one: the file there is the previous run's, so skip it and wait for the new one.
    /// </param>
    public LogTail(string path, Action<List<string>, bool> onLines, bool replayTail)
    {
        _path = path;
        _onLines = onLines;
        if (File.Exists(path))
        {
            using var fs = Open();
            _head = ReadHead(fs);
            _pos = fs.Length;
            if (replayTail)
            {
                // The tail of what is already there, starting on a line boundary.
                _replaying = true;
                _pos = Math.Max(0, fs.Length - 48_000);
                if (_pos > 0)
                {
                    fs.Position = _pos;
                    int b;
                    while ((b = fs.ReadByte()) >= 0 && b != '\n') { }
                    _pos = fs.Position;
                }
            }
        }
        _ = Loop();
    }

    async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { ReadNew(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (Exception e) { ServerManager.NoteProblem($"Reading {_path}: {e}"); } // one odd line must not end the console
            await Task.Delay(250).ConfigureAwait(false);
        }
    }

    FileStream Open() => new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    static byte[] ReadHead(FileStream fs)
    {
        var head = new byte[Math.Min(64, fs.Length)];
        fs.Position = 0;
        fs.ReadExactly(head);
        return head;
    }

    void ReadNew()
    {
        if (!File.Exists(_path)) return;
        using var fs = Open();
        var head = ReadHead(fs);
        var replaced = fs.Length < _pos || (_head.Length > 0 && !head.AsSpan(0, Math.Min(head.Length, _head.Length))
            .SequenceEqual(_head.AsSpan(0, Math.Min(head.Length, _head.Length))));
        if (replaced)
        {
            _pos = 0;
            _partial.Clear();
            _decoder = Encoding.UTF8.GetDecoder();
            _replaying = false;
        }
        if (head.Length > _head.Length || replaced) _head = head;
        if (fs.Length == _pos) return;

        fs.Position = _pos;
        var bytes = new byte[Math.Min(fs.Length - _pos, 1 << 20)];
        var n = fs.Read(bytes);
        _pos += n;
        var chars = new char[_decoder.GetCharCount(bytes, 0, n)];
        _decoder.GetChars(bytes, 0, n, chars, 0);
        _partial.Append(chars);

        var text = _partial.ToString();
        var lastNl = text.LastIndexOf('\n');
        if (lastNl < 0) return;
        _partial.Clear().Append(text.AsSpan(lastNl + 1));
        var lines = text[..lastNl].Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var old = _replaying;
        _replaying = false; // only the first read is history; everything after is live
        if (lines.Count > 0) _onLines(lines, old);
    }

    public void Dispose() => _cts.Cancel();
}

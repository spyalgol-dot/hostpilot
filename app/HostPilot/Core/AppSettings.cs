namespace HostPilot.Core;

/// <summary>HostPilot's own settings for this PC, in settings.json. What belongs to one server is in ServerConfig.</summary>
public sealed class AppSettings
{
    public int Port { get; set; } = 8765;
    /// <summary>Open with Windows and start the servers that were on when the PC went down.</summary>
    public bool ComeBack { get; set; }
    /// <summary>When the PC may not fall asleep by itself: "players" while friends play, "on" while any server is on, or "off".</summary>
    public string KeepAwake { get; set; } = "players";
    /// <summary>Show a Windows notification when something goes wrong (Notices).</summary>
    public bool Notify { get; set; } = true;
    /// <summary>A Discord webhook of the host's own that gets the same warnings, for when they're away. Empty: off.</summary>
    public string? AlertHook { get; set; }

    static readonly object Gate = new();
    static AppSettings? _now;
    static string File => Path.Combine(Paths.Root, "settings.json");

    public static AppSettings Now
    {
        get
        {
            lock (Gate)
            {
                if (_now != null) return _now;
                var had = System.IO.File.Exists(File);
                _now = Json.ReadOrSetAside<AppSettings>(File) ?? new AppSettings(); // a damaged file: defaults, kept as settings.json.broken
                if (!had) Json.Write(File, _now);
                return _now;
            }
        }
    }

    public static string Where => File;

    public static void Change(Action<AppSettings> change)
    {
        var now = Now;
        lock (Gate)
        {
            change(now);
            Json.Write(File, now);
        }
    }
}

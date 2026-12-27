using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>One port of a custom server: the server's port plus Offset.</summary>
public sealed class CustomPort
{
    public int Offset { get; set; }
    public string Proto { get; set; } = "udp";
    public string What { get; set; } = "game";
}

/// <summary>
/// A server HostPilot doesn't know: any program in the server folder, started with the command line the host types.
/// It gets the same basics as the built-in games: start and stop, crash restarts, the console, backups of one folder,
/// updates (when it came from Steam), Discord and the ways for friends to connect. Stored in hostpilot.json.
/// </summary>
public sealed class CustomServer
{
    /// <summary>What the host calls the game ("Terraria", "Project Zomboid"); shown where a game's name goes.</summary>
    public string Title { get; set; } = "";
    /// <summary>The program to start, relative to the server folder (.exe, .bat or .cmd).</summary>
    public string Exe { get; set; } = "";
    /// <summary>Its command line. {port}, {name}, {password}, {players} and {dir} are filled in on every start.</summary>
    public string Args { get; set; } = "";
    public List<CustomPort> Ports { get; set; } = [new()];
    /// <summary>A log file the game writes itself (relative); empty: HostPilot saves what the program prints.</summary>
    public string? LogFile { get; set; }
    /// <summary>A console line that means friends can join; empty: up once it has run a minute.</summary>
    public string? ReadyText { get; set; }
    /// <summary>The folder backups keep (relative); empty: no backups.</summary>
    public string? SaveDir { get; set; }
    /// <summary>The Steam app ID it was downloaded with, so Update works; 0 when it came from a folder.</summary>
    public int SteamAppId { get; set; }
}

public static partial class CustomServers
{
    public const string OutputLog = "hostpilot-server.log";
    static readonly string[] Runnable = [".exe", ".bat", ".cmd"];

    /// <summary>The game definition HostPilot runs a custom server with.</summary>
    public static GameDef Def(GameDef template, CustomServer c)
    {
        var ports = c.Ports is { Count: > 0 }
            ? c.Ports.Select(p => new GamePort(p.Offset, p.Proto == "tcp" ? "tcp" : "udp", string.IsNullOrWhiteSpace(p.What) ? "game" : p.What.Trim())).ToArray()
            : template.Ports;
        var captured = string.IsNullOrWhiteSpace(c.LogFile);
        return template with
        {
            Name = string.IsNullOrWhiteSpace(c.Title) ? template.Name : c.Title.Trim(),
            SteamAppId = c.SteamAppId,
            Ports = ports,
            Exe = c.Exe ?? "",
            ArgLine = c.Args ?? "",
            CaptureOutput = captured,
            LogFile = captured ? OutputLog : c.LogFile!.Trim(),
            ReadyText = string.IsNullOrWhiteSpace(c.ReadyText) ? null : c.ReadyText.Trim(),
            SaveDir = string.IsNullOrWhiteSpace(c.SaveDir) ? null : c.SaveDir.Trim(),
            Check = s => CheckSetup(c, s),
        };
    }

    /// <summary>The command line with this start's values in place of {port}, {name}, {password}, {players} and {dir}.</summary>
    public static string FillArgs(string? template, GameSetup s) => (template ?? "")
        .Replace("{port}", s.Port.ToString(), StringComparison.OrdinalIgnoreCase)
        .Replace("{name}", s.Name, StringComparison.OrdinalIgnoreCase)
        .Replace("{password}", s.Password ?? "", StringComparison.OrdinalIgnoreCase)
        .Replace("{players}", s.MaxPlayers.ToString(), StringComparison.OrdinalIgnoreCase)
        .Replace("{dir}", s.Dir, StringComparison.OrdinalIgnoreCase);

    /// <summary>What stops this server from starting with these settings, in words, or null.</summary>
    static string? CheckSetup(CustomServer c, GameSetup s)
    {
        if (string.IsNullOrWhiteSpace(c.Exe)) return "Pick the program that starts this server (Settings, under How it starts).";
        // The command line goes through cmd.exe, where these characters mean something else.
        if (Unsafe(s.Name) || Unsafe(s.Password)) return "Leave & | < > ^ and % out of the name and password of a custom server.";
        foreach (var p in c.Ports)
            if (s.Port + p.Offset is < 1024 or > 65535) return $"Port {s.Port + p.Offset} is outside 1024 to 65535. Change the port or the extra ports.";
        return null;
    }

    static bool Unsafe(string? s) => s != null && s.IndexOfAny(['&', '|', '<', '>', '^', '%']) >= 0;

    /// <summary>Checks settings the host typed and tidies them; throws with what to change.</summary>
    public static CustomServer Validate(CustomServer c, string dir, bool needExe)
    {
        var title = (c.Title ?? "").Trim();
        if (title.Length is 0 or > 64 || !Games.SafeText(title)) throw new InvalidOperationException("Name the game in up to 64 characters, without quotes.");
        var exe = Relative(c.Exe, dir, "program");
        if (exe.Length > 0 && !Runnable.Contains(Path.GetExtension(exe).ToLowerInvariant()))
            throw new InvalidOperationException("The program has to be an .exe, .bat or .cmd file.");
        if (needExe && exe.Length == 0) throw new InvalidOperationException("Pick the program that starts the server.");
        if (exe.Length > 0 && !File.Exists(Path.Combine(dir, exe))) throw new InvalidOperationException($"{exe} isn't in the server folder.");
        var args = (c.Args ?? "").Trim();
        if (args.Length > 1000 || args.Any(char.IsControl)) throw new InvalidOperationException("Keep the command line on one line, under 1000 characters.");
        var ports = (c.Ports ?? []).Where(p => p != null).ToList();
        if (ports.Count == 0) ports.Add(new CustomPort());
        if (ports.Count > 8) throw new InvalidOperationException("A custom server can use up to 8 ports.");
        foreach (var p in ports)
        {
            if (p.Proto is not ("udp" or "tcp")) throw new InvalidOperationException("Each port is UDP or TCP.");
            if (p.Offset is < -1000 or > 5000) throw new InvalidOperationException("Extra ports have to be near the main port (within 1000 below to 5000 above).");
            p.What = string.IsNullOrWhiteSpace(p.What) ? "game" : p.What.Trim()[..Math.Min(p.What.Trim().Length, 32)];
        }
        if (ports.GroupBy(p => (p.Offset, p.Proto)).Any(g => g.Count() > 1)) throw new InvalidOperationException("The same port is listed twice.");
        var ready = (c.ReadyText ?? "").Trim();
        if (ready.Length > 200) throw new InvalidOperationException("Keep the \"ready\" text under 200 characters.");
        return new CustomServer
        {
            Title = title,
            Exe = exe,
            Args = args,
            Ports = ports,
            LogFile = Relative(c.LogFile, dir, "log file") is { Length: > 0 } log ? log : null,
            ReadyText = ready.Length == 0 ? null : ready,
            SaveDir = Relative(c.SaveDir, dir, "save folder") is { Length: > 0 } save ? save : null,
            SteamAppId = Math.Max(0, c.SteamAppId),
        };
    }

    /// <summary>A path the host typed, made relative to the server folder; throws when it points outside it.</summary>
    internal static string Relative(string? path, string dir, string what)
    {
        var p = (path ?? "").Trim().Trim('"').Replace('/', '\\');
        if (p.Length == 0) return "";
        var root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        var full = Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(root, p));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The {what} has to be inside the server folder.");
        return full[root.Length..];
    }

    /// <summary>Programs in the server folder that could start it, likeliest first (a "server" in the name, then near the top).</summary>
    public static List<string> Programs(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        var root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
                .Where(f => Runnable.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .Take(2000).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        return files.Select(f => Path.GetFullPath(f)[root.Length..])
            .Where(f => !HelperRegex().IsMatch(Path.GetFileName(f)))
            .OrderByDescending(f => ServerRegex().IsMatch(Path.GetFileName(f)))
            .ThenBy(f => f.Count(ch => ch == '\\'))
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Take(100).ToList();
    }

    /// <summary>Installers, crash reporters and the like: never the server itself.</summary>
    [GeneratedRegex(@"^(unins|vc_?redist|vcredist|dxsetup|dotnet|crashhandler|unitycrashhandler|crashreport|steamcmd|steamerrorreporter|ue4prereq|uninstall|setup)", RegexOptions.IgnoreCase)]
    private static partial Regex HelperRegex();

    [GeneratedRegex(@"server|dedicated|srcds|start", RegexOptions.IgnoreCase)]
    private static partial Regex ServerRegex();
}

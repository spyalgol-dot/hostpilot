using System.Text;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Project Zomboid's server is a Java program that its own StartServer64.bat starts, with a long line that changes from
/// build to build. HostPilot reads the line out of that file at every start and runs Java itself: the file waits for a
/// key at the end, and gives no way to set the memory or keep the saves in the server's own folder.
/// </summary>
public static partial class Zomboid
{
    public const string Java = @"jre64\bin\java.exe";
    const string Starter = "StartServer64.bat", Main = "zombie.network.GameServer";
    /// <summary>The name of its settings and saves inside the Zomboid folder.</summary>
    const string Name = "hostpilot";

    public static IEnumerable<string> Args(GameSetup s)
    {
        var path = Path.Combine(s.Dir, Starter);
        if (!File.Exists(path)) throw new InvalidOperationException($"{Starter} is missing. Update the game from its Settings page.");
        var args = Read(File.ReadAllText(path)) ?? throw new InvalidOperationException($"HostPilot can't read this version's {Starter}. Update the game from its Settings page, or delete that file first if you changed it.");
        var ram = Math.Clamp(s.RamMb, 1024, 65536);
        return
        [
            $"-Xms{Math.Min(ram, 1024)}m", $"-Xmx{ram}m", .. args, Main, "-statistic", "0",
            $"-cachedir={Path.Combine(s.Dir, "Zomboid")}", "-servername", Name, "-adminpassword", s.Secret ?? "",
        ];
    }

    /// <summary>Java's own settings from the .bat, up to the program's name, without its memory limits. Null when there's no such line.</summary>
    internal static List<string>? Read(string bat)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? line = null;
        foreach (var raw in bat.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()))
        {
            if (Setting().Match(raw) is { Success: true } m) known[m.Groups[1].Value] = m.Groups[2].Value.Trim().TrimEnd('"');
            else if (raw.Contains(Main) && !Remark().IsMatch(raw)) line = raw;
        }
        if (line == null) return null;
        line = Variable().Replace(line, m => known.GetValueOrDefault(m.Groups[1].Value, ""));
        var words = Words(line[..line.IndexOf(Main, StringComparison.Ordinal)]);
        var java = words.FindIndex(w => w.EndsWith("java.exe", StringComparison.OrdinalIgnoreCase) || w.EndsWith("java", StringComparison.OrdinalIgnoreCase));
        if (java < 0) return null;
        var args = words.Skip(java + 1).Where(w => !w.StartsWith("-Xm")).ToList();
        return args.Contains("-cp") || args.Contains("-classpath") ? args : null;
    }

    static List<string> Words(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var (quoted, any) = (false, false);
        foreach (var c in line)
        {
            if (c == '"') (quoted, any) = (!quoted, true);
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any || word.Length > 0) words.Add(word.ToString());
                word.Clear();
                any = false;
            }
            else word.Append(c);
        }
        if (any || word.Length > 0) words.Add(word.ToString());
        return words;
    }

    /// <summary>Its settings file: the game fills in everything that isn't there, HostPilot only what it looks after.</summary>
    public static void Prepare(GameSetup s)
    {
        var path = Path.Combine(s.Dir, "Zomboid", "Server", Name + ".ini");
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : ["Public=false", "Open=true", "UPnP=false", "PauseEmpty=true"];
        void Set(string key, string value)
        {
            var at = lines.FindIndex(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
            if (at < 0) lines.Add($"{key}={value}");
            else lines[at] = $"{key}={value}";
        }
        Set("PublicName", s.Name);
        Set("Password", s.Password ?? "");
        Set("MaxPlayers", Math.Clamp(s.MaxPlayers, 1, 100).ToString());
        Set("DefaultPort", s.Port.ToString());
        Set("UDPPort", (s.Port + 1).ToString());
        Set("RCONPort", s.ConsolePort.ToString());
        Set("RCONPassword", s.Secret ?? "");
        Files.WriteAtomic(path, string.Join(Environment.NewLine, lines) + Environment.NewLine);
    }

    [GeneratedRegex(@"^@?set\s+""?(\w+)=(.*)$", RegexOptions.IgnoreCase)] private static partial Regex Setting();
    [GeneratedRegex(@"^@?(rem\b|::)", RegexOptions.IgnoreCase)] private static partial Regex Remark();
    [GeneratedRegex(@"%(\w+)%")] private static partial Regex Variable();
}

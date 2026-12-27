using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// "Report a problem": what someone needs to find a bug, as text the user reads before it goes anywhere. HostPilot sends
/// nothing: the user copies it, or opens GitHub's own form in their browser. Addresses, names and keys are taken out first.
/// </summary>
public static partial class ProblemReport
{
    public const string Issues = "https://github.com/spyalgol-dot/hostpilot/issues/new";
    /// <summary>Where the window writes what closed it (App.xaml.cs).</summary>
    public static string CrashFile => Path.Combine(Path.GetTempPath(), "HostPilot-crash.txt");
    const int LogLines = 60, Problems = 15;

    /// <summary>What must not be in a report, and what stands there instead.</summary>
    public sealed record Private(string Text, string Instead);

    public static string Write(string what, string version, ServerInstance? s)
    {
        var text = new StringBuilder("What happened\n").Append(string.IsNullOrWhiteSpace(what) ? "(not filled in)" : what.Trim()).Append("\n\nThis PC\n");
        var (total, free, _) = SystemInfo.Memory();
        text.Append($"HostPilot {version}\n{RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture}\n{Environment.ProcessorCount} cores, {total / 1024.0:0.#} GB of memory, {free / 1024.0:0.#} GB free\n");
        if (s != null) text.Append("\nThe server\n").Append(About(s));
        if (LastProblems() is { Count: > 0 } problems) text.Append("\nWhat HostPilot noted lately\n").AppendJoin('\n', problems).Append('\n');
        if (LastCrash() is { } crash) text.Append("\nWhen HostPilot last closed by itself\n").Append(crash).Append('\n');
        if (s != null && s.Log() is { Count: > 0 } log) text.Append("\nThe server's last lines\n").AppendJoin('\n', log.TakeLast(LogLines)).Append('\n');
        return Clean(text.ToString(), Hidden(s));
    }

    static string About(ServerInstance s)
    {
        var c = s.Config;
        var about = new StringBuilder(s.IsMinecraft ? $"Minecraft {c.McVersion}, {ServerTypes.Find(c.Loader)?.Name ?? c.Loader} {c.LoaderVersion}\n" : $"{s.Game.Name}\n");
        about.Append($"State: {s.State.ToString().ToLowerInvariant()}. Memory: {c.RamMb} MB. Friends join over: {c.Connection}\n");
        if (s.IsMinecraft && Mods.List(s) is { Count: > 0 } mods)
            about.Append($"{mods.Count} mods or plugins: ").AppendJoin(", ", mods.Take(60).Select(m => $"{m.Name} {m.Version}{(m.Enabled ? "" : " (off)")}")).Append(mods.Count > 60 ? ", …\n" : "\n");
        return about.ToString();
    }

    static List<string> LastProblems()
    {
        try { return File.Exists(ServerManager.ProblemLog) ? File.ReadLines(ServerManager.ProblemLog).TakeLast(Problems).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The last crash of the app itself, when it's from the past week.</summary>
    static string? LastCrash()
    {
        try
        {
            var f = new FileInfo(CrashFile);
            return f.Exists && DateTime.UtcNow - f.LastWriteTimeUtc < TimeSpan.FromDays(7) ? string.Join('\n', File.ReadLines(f.FullName).Take(25)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The names and keys HostPilot knows: this PC, its user, the server and everyone who played on it.</summary>
    static List<Private> Hidden(ServerInstance? s)
    {
        var list = new List<Private> { new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "<your folder>"), new(Environment.UserName, "<you>"), new(Environment.MachineName, "<this PC>") };
        if (DiscordBot.Settings.Token is { Length: > 0 } bot) list.Add(new(bot, "<key>"));
        if (s == null) return list;
        var c = s.Config;
        foreach (var secret in new[] { c.LinkToken, c.GamePassword, c.DiscordWebhook, c.MineskinKey, c.ConsoleSecret }.Concat(c.InviteKeys.Values)) if (secret is { Length: > 0 }) list.Add(new(secret, "<key>"));
        list.Add(new(c.Name, "<server>"));
        list.Add(new(Path.GetFileName(s.Dir), "<server>"));
        if (s.IsMinecraft) list.AddRange(PlayerDirectory.List(s).Select(p => p.Name).Concat(s.Players).Concat(c.Owners).Where(n => n.Length > 2)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select((n, i) => new Private(n, $"<player {i + 1}>")));
        return list;
    }

    /// <summary>The text without what identifies someone. Known names go as whole words; addresses, mail and keys by their shape.</summary>
    public static string Clean(string text, IEnumerable<Private> hidden)
    {
        text = Colours().Replace(text, "");
        // The longest first: a folder holds the user's name, a web address holds a key.
        foreach (var h in hidden.Where(h => h.Text.Trim().Length > 1).OrderByDescending(h => h.Text.Length))
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}_]){Regex.Escape(h.Text)}(?![\p{{L}}\p{{N}}_])", h.Instead.Replace("$", "$$"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        text = UserFolder().Replace(text, "$1<name>");
        text = Webhook().Replace(text, "<key>");
        text = Mail().Replace(text, "<email>");
        text = Uuid().Replace(text, "<id>");
        text = Ip6().Replace(text, m => m.Value is "::1" or "::" || Clock().IsMatch(m.Value) || !System.Net.IPAddress.TryParse(m.Value, out _) ? m.Value : "<address>");
        text = Ip4().Replace(text, m => m.Value is "127.0.0.1" or "0.0.0.0" || !IsAddress(m) ? m.Value : "<address>");
        text = Tunnel().Replace(text, "<address>");
        return Secret().Replace(text, "$1<key>");
    }

    static bool IsAddress(Match m) => m.Value.Split('.').All(p => int.Parse(p) <= 255);

    /// <summary>GitHub's form with a title and a first line; the report itself is on the clipboard, because an address only holds so much.</summary>
    public static string Link(string what)
    {
        var first = Clean(what, []).ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "Something went wrong";
        if (first.Length > 80) first = first[..79].TrimEnd() + "…";
        return $"{Issues}?title={Uri.EscapeDataString(first)}&body={Uri.EscapeDataString("Paste the report here: click in this box and press Ctrl+V.")}";
    }

    [GeneratedRegex(@"\x1b\[[0-9;]*m|§.")] private static partial Regex Colours();
    [GeneratedRegex(@"([A-Za-z]:[\\/]+Users[\\/]+|/home/)[^\\/\r\n:""']+")] private static partial Regex UserFolder();
    [GeneratedRegex(@"https://\S*discord(?:app)?\.com/api/webhooks/\S+", RegexOptions.IgnoreCase)] private static partial Regex Webhook();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")] private static partial Regex Mail();
    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\b")] private static partial Regex Uuid();
    [GeneratedRegex(@"(?<![\w:.])(?:[0-9a-fA-F]{0,4}:){2,7}[0-9a-fA-F]{0,4}(?![\w:.])")] private static partial Regex Ip6();
    [GeneratedRegex(@"^\d{1,2}:\d{2}:\d{2}$")] private static partial Regex Clock();
    [GeneratedRegex(@"(?<![\w.+-])\d{1,3}(?:\.\d{1,3}){3}(?![\w.+-])")] private static partial Regex Ip4();
    [GeneratedRegex(@"\b[\w-]+(?:\.[\w-]+)*\.(?:ts\.net|ply\.gg|playit\.gg|joinmc\.link)\b", RegexOptions.IgnoreCase)] private static partial Regex Tunnel();
    [GeneratedRegex(@"((?:pass(?:word)?|token|secret|api[-_ ]?key|authorization)\b[""']?\s*[:=]\s*(?:Bearer\s+)?)[""']?[^\s""',;]{4,}[""']?", RegexOptions.IgnoreCase)] private static partial Regex Secret();
}

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace HostPilot.Tests;

/// <summary>The translations: a value, a link or a bold word that gets lost in one breaks the sentence on the page.</summary>
public partial class LanguageTests
{
    static string Panel([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "HostPilot", "wwwroot");
    static string[] Codes() => Directory.GetFiles(Path.Combine(Panel(), "lang"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal).ToArray();
    static Dictionary<string, string> Words(string code) => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Panel(), "lang", code + ".json")))!;

    [GeneratedRegex(@"\{(\d+)\}")] private static partial Regex Hole();
    [GeneratedRegex(@"\{(\d+)\?[^{}]*\}")] private static partial Regex Plural();
    [GeneratedRegex(@"</?\d+/?>")] private static partial Regex Tag();

    [Fact]
    public void EveryLanguageInTheListHasItsFileAndPhonesGetItToo()
    {
        var offered = Regex.Matches(File.ReadAllText(Path.Combine(Panel(), "words.js")).Split("LANGUAGES = ")[1].Split('\n')[0], @"\['([a-z]+)'").Select(m => m.Groups[1].Value).Where(c => c != "en");
        Assert.Equal(offered.Order(StringComparer.Ordinal), Codes());
        foreach (var code in Codes()) Assert.Equal($"lang/{code}.json", PhonePanel.Pages[$"/lang/{code}.json"].File);
    }

    [Fact]
    public void EveryTranslationKeepsWhatIsInTheEnglish()
    {
        var wrong = new List<string>();
        var english = Words(Codes()[0]).Keys.ToHashSet();
        foreach (var code in Codes())
        {
            var words = Words(code);
            if (!english.SetEquals(words.Keys)) wrong.Add($"{code}: not the same texts as {Codes()[0]}");
            foreach (var (key, text) in words)
            {
                var holes = Hole().Matches(key).Select(m => m.Groups[1].Value).ToHashSet();
                var shown = Hole().Matches(text).Select(m => m.Groups[1].Value).ToHashSet();
                var plurals = Plural().Matches(text).Select(m => m.Groups[1].Value).ToHashSet();
                // A text that writes the plural itself may leave out the piece English uses for it, like "is" or "are".
                var lost = plurals.Count == 0 && !shown.SetEquals(holes);
                if (text.Trim().Length == 0 || lost || !shown.IsSubsetOf(holes) || !plurals.IsSubsetOf(holes)
                    || !Tag().Matches(key).Select(m => m.Value).Order(StringComparer.Ordinal).SequenceEqual(Tag().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal)))
                    wrong.Add($"{code}: {key} -> {text}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(20)));
    }
}

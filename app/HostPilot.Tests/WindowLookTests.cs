using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HostPilot.Core;
using Xunit;

namespace HostPilot.Tests;

public class WindowLookTests
{
    [Fact]
    public void ItTakesTwoPlainColoursAndNothingElse()
    {
        Assert.Equal(new WindowLook("#e8edf5", "#1a2230"), WindowLook.Parse("""{"side":"#e8edf5","text":"#1a2230"}"""));
        foreach (var bad in new[] { "", "null", "\"#e8edf5\"", "{}", """{"side":"#fff","text":"#1a2230"}""", """{"side":"#e8edf5\n","text":"#1a2230"}""",
                     """{"side":"red","text":"#1a2230"}""", """{"side":"#e8edf5"}""", """{"side":1,"text":2}""", "[1]" })
            Assert.Null(WindowLook.Parse(bad));
    }

    [Fact]
    public void TheTitleBarGetsItsColourTheWayWindowsWritesIt()
    {
        Assert.Equal(0x0f1215, WindowLook.Bgr("#15120f"));
        Assert.Equal(0x0000ff, WindowLook.Bgr("#ff0000"));
        Assert.True(WindowLook.Default.Dark);
        Assert.False(new WindowLook("#e8edf5", "#1a2230").Dark);
    }

    static string Css([CallerFilePath] string here = "") => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "HostPilot", "wwwroot", "style.css"));

    [Fact]
    public void TheFirstWindowMatchesThePanelsFirstTheme() =>
        Assert.Contains($"--side: {WindowLook.Default.Side};", Css().Split('}')[0]);

    /// <summary>The Assistant's drawer is as tall as the window, however long the chat is, so the chat scrolls inside it.</summary>
    [Fact]
    public void ALongChatNeverMakesTheAssistantTallerThanTheWindow() =>
        Assert.Matches(@"\.drawer-back \{[^}]*grid-template-rows: minmax\(0, 1fr\);", Css());

    /// <summary>Text on every theme's surfaces has the contrast people need to read it (WCAG AA, 4.5 to 1).</summary>
    [Fact]
    public void EveryThemeCanBeRead()
    {
        static double Light(string c)
        {
            double Part(int at)
            {
                var v = Convert.ToInt32(c.Substring(at, 2), 16) / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);
        }
        var themes = Regex.Matches(Css(), @"data-theme=(\w+)\][^{]*\{([^}]*)\}").Select(m => (Name: m.Groups[1].Value,
            Colours: Regex.Matches(m.Groups[2].Value, "--([\\w-]+): (#[0-9a-f]{6});").ToDictionary(c => c.Groups[1].Value, c => c.Groups[2].Value))).ToList();
        Assert.Equal(8, themes.Count);
        foreach (var (name, c) in themes)
            foreach (var on in new[] { "bg", "side", "surface", "surface-2", "field" })
                foreach (var text in new[] { "text", "text-2", "muted", "accent", "good", "info", "warn", "danger", "violet" })
                {
                    var (a, b) = (Light(c[text]), Light(c[on]));
                    Assert.True((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) >= 4.5, $"{name}: {text} on {on}");
                }
    }
}

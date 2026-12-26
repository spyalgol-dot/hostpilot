using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// The two colours the desktop window takes over from the panel's theme: the one around the page, and its text. The title
/// bar wears them, and they're kept in a file so the window opens in them instead of flashing another colour first.
/// </summary>
public sealed partial record WindowLook(string Side, string Text)
{
    /// <summary>Ember, the theme a new install starts with.</summary>
    public static readonly WindowLook Default = new("#15120f", "#f4ede5");

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    static string Saved => Path.Combine(Paths.Root, "window.json");

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z")]
    private static partial Regex Colour();

    /// <summary>What the page (or the file) says, or null when it isn't two plain colours.</summary>
    public static WindowLook? Parse(string json)
    {
        try
        {
            var look = JsonSerializer.Deserialize<WindowLook>(json, Json);
            return look is { Side: { } s, Text: { } t } && Colour().IsMatch(s) && Colour().IsMatch(t) ? look : null;
        }
        catch (JsonException) { return null; }
    }

    public static WindowLook Load()
    {
        try { return Parse(File.ReadAllText(Saved)) ?? Default; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Default; }
    }

    public void Save()
    {
        try { File.WriteAllText(Saved, JsonSerializer.Serialize(this, Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next start shows the old colours for a moment */ }
    }

    /// <summary>A colour the way Windows wants it for a title bar: blue, green, red.</summary>
    public static int Bgr(string colour)
    {
        var rgb = Convert.ToInt32(colour[1..], 16);
        return (rgb & 0xff) << 16 | rgb & 0xff00 | rgb >> 16;
    }

    /// <summary>Whether the title bar's buttons should be drawn for a dark background.</summary>
    public bool Dark
    {
        get
        {
            var c = Convert.ToInt32(Side[1..], 16);
            return (c >> 16) * 299 + (c >> 8 & 0xff) * 587 + (c & 0xff) * 114 < 128_000;
        }
    }
}

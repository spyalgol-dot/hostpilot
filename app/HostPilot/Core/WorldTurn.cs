using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Whose turn it is with a world that goes back and forth between friends' PCs (see <see cref="WorldSend"/>). Each PC
/// keeps its own note, in the server's .hostpilot folder. A PC gives its turn away before the friend gets it, so if the
/// connection drops in between, nobody has it for a moment, never both.
/// </summary>
/// <param name="World">The same on every PC that plays this world.</param>
/// <param name="Mine">This PC may start the server.</param>
/// <param name="Friend">Who it went to, or who it came from.</param>
/// <param name="Round">How often it has been handed on. A turn that comes back is always newer than the one that was given away.</param>
/// <param name="Taken">The host took it back without the friend, so the friend may still be playing their copy.</param>
public sealed partial record WorldTurn(string World, bool Mine, string Friend, DateTime Since, int Round, bool Taken = false)
{
    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex WorldId();

    public static bool IsWorld(string? id) => id != null && WorldId().IsMatch(id);
    static string FileOf(string dir) => Path.Combine(dir, ".hostpilot", "turn.json");

    internal static WorldTurn? Load(string dir)
    {
        try { return Json.Read<WorldTurn>(FileOf(dir)) is { Friend: not null } t && IsWorld(t.World) ? t : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void Save(string dir, WorldTurn? turn)
    {
        if (turn != null) Json.Write(FileOf(dir), turn);
        else File.Delete(FileOf(dir));
    }

    /// <summary>Why the server doesn't start while the friend has the turn.</summary>
    internal string NotNow => $"It's {Friend}'s turn with this world, so this PC doesn't start it: two PCs playing on at once would make two worlds. Ask {Friend} to send it back (World page).";
}

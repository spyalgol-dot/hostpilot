using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Folders on this PC whose files also end up somewhere else: synced cloud folders (OneDrive, Google Drive, Dropbox,
/// iCloud) and other drives. Only looks for them; HostPilot never signs in to any of these.
/// </summary>
public static class OtherPlaces
{
    /// <param name="Kind">"cloud" (another program uploads what's put there) or "drive".</param>
    public sealed record Place(string Path, string Name, string Kind);

    /// <summary>An asleep network drive can take half a minute to answer: this gives up after a few seconds.</summary>
    public static async Task<List<Place>> FindAsync()
    {
        try { return await Task.Run(Find).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { return Clouds().ToList(); }
    }

    static List<Place> Find() =>
        Clouds().Concat(Drives()).DistinctBy(p => System.IO.Path.TrimEndingDirectorySeparator(p.Path), StringComparer.OrdinalIgnoreCase).ToList();

    static IEnumerable<Place> Clouds()
    {
        foreach (var (variable, name) in new[] { ("OneDriveConsumer", "OneDrive"), ("OneDriveCommercial", "OneDrive (work or school)"), ("OneDrive", "OneDrive") })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } dir && Directory.Exists(dir)) yield return new(dir, name, "cloud");
        foreach (var data in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            var info = System.IO.Path.Combine(Environment.GetFolderPath(data), "Dropbox", "info.json");
            string? text = null;
            try { if (File.Exists(info)) text = File.ReadAllText(info); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            foreach (var dir in text == null ? [] : DropboxFolders(text))
                if (Directory.Exists(dir)) yield return new(dir, "Dropbox", "cloud");
        }
        var icloud = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "iCloudDrive");
        if (Directory.Exists(icloud)) yield return new(icloud, "iCloud Drive", "cloud");
    }

    /// <summary>Dropbox writes where its folders are: {"personal": {"path": "C:\\Users\\me\\Dropbox", …}, "business": …}.</summary>
    internal static List<string> DropboxFolders(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject o
                ? o.Select(a => a.Value is JsonObject account ? account["path"]?.ToString() : null).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList()
                : [];
        }
        catch (System.Text.Json.JsonException) { return []; }
    }

    static IEnumerable<Place> Drives()
    {
        var own = Files.DriveOf(Paths.Root);
        foreach (var d in DriveInfo.GetDrives())
        {
            // Linux lists everything it has mounted, its own insides too. Disks and sticks people add are under these.
            if (!OperatingSystem.IsWindows() && !new[] { "/media/", "/mnt/", "/run/media/" }.Any(d.Name.StartsWith)) continue;
            Place? place = null;
            try
            {
                if (d.IsReady && !string.Equals(d.Name, own, StringComparison.OrdinalIgnoreCase)
                    && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network)
                    // Google Drive for desktop shows up as a drive whose real folder is "My Drive" (named in the user's language).
                    place = d.VolumeLabel == "Google Drive"
                        ? new(Directory.GetDirectories(d.Name).Where(x => !System.IO.Path.GetFileName(x).StartsWith('.') && !System.IO.Path.GetFileName(x).StartsWith('$'))
                            .OrderByDescending(x => System.IO.Path.GetFileName(x) == "My Drive").FirstOrDefault() ?? d.Name, "Google Drive", "cloud")
                        : new(d.Name, $"{(d.VolumeLabel.Length > 0 ? d.VolumeLabel : "Drive")} ({d.Name.TrimEnd('\\')}), {d.AvailableFreeSpace >> 30} GB free", "drive");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a drive that's just been pulled out */ }
            if (place != null) yield return place;
        }
    }
}

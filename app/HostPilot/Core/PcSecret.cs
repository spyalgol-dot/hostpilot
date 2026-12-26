#if !LINUX
using System.Security.Cryptography;
#endif

namespace HostPilot.Core;

/// <summary>
/// A small file with a key in it. On Windows it's locked to this Windows user, so a copy of the file is worth nothing.
/// Linux has no such lock for a program without a screen: there only this user may read the file, like an SSH key.
/// </summary>
internal static class PcSecret
{
    public static void Write(string file, byte[] secret)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
#if LINUX
        var tmp = file + ".tmp";
        File.Delete(tmp); // an old one keeps its old rights
        using (var f = new FileStream(tmp, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            f.Write(secret);
        Files.MoveOver(tmp, file);
#else
        File.WriteAllBytes(file + ".tmp", ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser));
        Files.MoveOver(file + ".tmp", file); // never half a key
#endif
    }

    /// <summary>Throws what reading a file throws, or CryptographicException when another user or PC locked it.</summary>
    public static byte[] Read(string file) =>
#if LINUX
        File.ReadAllBytes(file);
#else
        ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
#endif
}

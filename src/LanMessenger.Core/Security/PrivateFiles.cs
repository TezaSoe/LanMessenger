namespace LanMessenger.Core.Security;

/// <summary>
/// Files that only this user may read. On macOS and Linux that is the file mode; on Windows the data
/// folder lies in the user's own profile, and the private key is encrypted for the user as well.
/// </summary>
internal static class PrivateFiles
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode Others =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>Creates the folder, or takes the access of other users away from an existing one.</summary>
    public static void ProtectDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
            return;
        var mode = File.GetUnixFileMode(path);
        if ((mode & Others) != 0)
            File.SetUnixFileMode(path, mode & ~Others);
    }

    /// <summary>Reads a file and repairs its mode first; refuses one that stays readable for others.</summary>
    public static byte[] Read(string path)
    {
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & Others) != 0)
        {
            File.SetUnixFileMode(path, OwnerOnly);
            if ((File.GetUnixFileMode(path) & Others) != 0)
                throw new SecurityDataException($"Other users of this computer can read {path}, and that cannot be changed on this drive.");
        }
        return File.ReadAllBytes(path);
    }

    /// <summary>Writes the whole file or nothing. It is never readable for others, not even for a moment.</summary>
    public static void Write(string path, ReadOnlySpan<byte> content)
    {
        var temp = path + ".tmp";
        File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = OwnerOnly;
        using (var stream = new FileStream(temp, options))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>
/// The identity key or the remembered keys of the peers cannot be used. The app must not go on with new
/// ones by itself: that would silently throw away what protects the user.
/// </summary>
public sealed class SecurityDataException(string message, Exception? inner = null) : Exception(message, inner);

using System.Security.Cryptography;
using System.Text;

namespace LanMessenger.Core.Instance;

/// <summary>
/// Names the local lock file (in the app data folder) and the IPC channel a running instance
/// listens on: a named pipe on Windows, a Unix domain socket elsewhere. Both are derived from
/// the data directory, so two launches with the same profile find each other.
/// </summary>
public static class InstanceEndpoints
{
    /// <summary>Unix domain socket paths are limited to ~104 bytes; longer paths fall back to the temp folder.</summary>
    private const int MaxSocketPathLength = 100;

    public static string LockFile(string dataDirectory) =>
        Path.Combine(dataDirectory, "instance.lock");

    public static string Channel(string dataDirectory)
    {
        var full = Path.GetFullPath(dataDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows())
            full = full.ToLowerInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))
            .ToLowerInvariant()[..16];

        if (OperatingSystem.IsWindows())
            return "lan-messenger-" + key;

        var socket = Path.Combine(dataDirectory, "instance.sock");
        return socket.Length <= MaxSocketPathLength
            ? socket
            : Path.Combine(Path.GetTempPath(), "lan-messenger-" + key + ".sock");
    }
}

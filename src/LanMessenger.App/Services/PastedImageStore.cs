using System.Globalization;
using System.IO;

namespace LanMessenger.App.Services;

/// <summary>
/// Clipboard images become PNG files in the "pasted" folder of the app data folder, so the compose box
/// can offer them like any file. A PNG is kept while a saved transfer still points at it; the rest go
/// once they are older than 30 days.
/// </summary>
public static class PastedImageStore
{
    public const string FolderName = "pasted";
    public const string FilePrefix = "Pasted image ";
    public const string Extension = ".png";
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>The "pasted" folder inside the app data folder.</summary>
    public static string ForDataFolder(string dataFolder) => Path.Combine(dataFolder, FolderName);

    /// <summary>"Pasted image 2026-12-15 143210.png", with a number instead of a name already taken.</summary>
    public static string NextFilePath(string folder, DateTimeOffset now)
    {
        var stem = FilePrefix + now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
        var candidate = Path.Combine(folder, stem + Extension);
        for (var n = 2; File.Exists(candidate); n++)
            candidate = Path.Combine(folder, $"{stem} ({n}){Extension}");
        return candidate;
    }

    /// <summary>Writes the PNG under a new name and returns its path; an existing file is never replaced.</summary>
    public static async Task<string> SaveAsync(string folder, byte[] png, DateTimeOffset now,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var path = NextFilePath(folder, now);
            try
            {
                // CreateNew: a file that appeared after the name check fails here instead of being overwritten.
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await stream.WriteAsync(png, ct).ConfigureAwait(false);
                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another paste took the name in the meantime; ask for the next one.
            }
        }
        throw new IOException("Could not find a free name for the pasted image.");
    }

    /// <summary>True for a PNG directly inside the pasted folder; every delete goes through this.</summary>
    public static bool IsPastedImage(string folder, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
            return false;
        return string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),
            Path.GetFullPath(folder), StringComparison.Ordinal);
    }

    /// <summary>Deletes the PNG of a chip that was removed before sending. Nothing outside the folder is touched.</summary>
    public static void Delete(string folder, string path)
    {
        if (!IsPastedImage(folder, path))
            return;
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Still open in another program; the 30-day cleanup will get it.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Deletes PNGs in the pasted folder that are older than <see cref="KeepFor"/> and that no saved
    /// transfer points at. Only files directly inside the folder are considered.
    /// </summary>
    public static int Cleanup(string folder, DateTimeOffset now, IEnumerable<string?> savedPaths)
    {
        if (!Directory.Exists(folder))
            return 0;
        var kept = new HashSet<string>(
            savedPaths.OfType<string>()
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(path)),
            StringComparer.Ordinal);
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*" + Extension))
        {
            if (kept.Contains(Path.GetFullPath(file)))
                continue;
            if (now - new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero) <= KeepFor)
                continue;
            try
            {
                File.Delete(file);
                removed++;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return removed;
    }
}

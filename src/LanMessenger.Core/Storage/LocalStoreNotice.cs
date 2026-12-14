namespace LanMessenger.Core.Storage;

/// <summary>
/// Names of the SQLite store used by this version and by the pre-rename builds.
/// The old file is never opened; it is left untouched so nobody loses history by upgrading.
/// </summary>
public static class LocalStoreNotice
{
    public const string FileName = "lanmessenger.db";
    public const string LegacyFileName = "messages.db";

    public static string? DescribeIfLegacyPresent(string dataDirectory)
    {
        var legacyPath = Path.Combine(dataDirectory, LegacyFileName);
        return File.Exists(legacyPath)
            ? $"Found {LegacyFileName} at {legacyPath}. It is from a build before the LanMessenger rename and is ignored; "
              + $"this version stores messages in {FileName}. The old file is left untouched and can be deleted."
            : null;
    }
}

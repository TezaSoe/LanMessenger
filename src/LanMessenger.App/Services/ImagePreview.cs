using Avalonia.Media.Imaging;

namespace LanMessenger.App.Services;

/// <summary>
/// Builds the small preview shown for picture transfers. The file is read once into memory through a
/// short-lived stream and closed straight away, so the image is never held open: on Windows an open
/// handle would block deleting, moving or renaming the received file while the app is running.
/// </summary>
public static class ImagePreview
{
    public const long MaxFileBytes = 32L * 1024 * 1024;

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];

    /// <summary>
    /// Reads an image file into memory, or returns null when the path is not a picture we preview or
    /// is too large. The returned bytes are independent of the file: it may be deleted afterwards,
    /// and even while the read is running deleting is allowed (<see cref="FileShare.Delete"/>).
    /// </summary>
    public static byte[]? ReadBytes(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            return null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxFileBytes)
                return null;
            using var buffer = new MemoryStream((int)file.Length);
            file.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Decodes a thumbnail from bytes already in memory; a broken image yields null.</summary>
    public static Bitmap? Decode(byte[] bytes, int width = 160)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return Bitmap.DecodeToWidth(stream, width);
        }
        catch
        {
            return null;
        }
    }
}

using System.IO;

namespace LanMessenger.App.Services;

/// <summary>
/// What a ⌘V / Ctrl+V should do, in the order the user expects: files on the clipboard first, then any
/// non-empty text, and only then an image. Text copied from a spreadsheet often sits next to a picture,
/// so the text must win; text that is a list of existing paths attaches those files instead.
/// </summary>
public static class ClipboardPaste
{
    public enum Kind
    {
        Nothing,
        Files,
        Text,
        Image
    }

    public static Kind Decide(bool hasFiles, string? text, bool hasImage) =>
        hasFiles ? Kind.Files
        : !string.IsNullOrWhiteSpace(text) ? Kind.Text
        : hasImage ? Kind.Image
        : Kind.Nothing;

    /// <summary>
    /// The existing files and folders named one per line in <paramref name="text"/>, quoted or not.
    /// Nothing is resolved against the current directory, and a line that does not exist is dropped.
    /// </summary>
    public static IReadOnlyList<string> ExistingPaths(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var paths = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var path = line.Trim().Trim('"');
            if (path.Length > 0 && (File.Exists(path) || Directory.Exists(path)))
                paths.Add(path);
        }
        return paths;
    }
}

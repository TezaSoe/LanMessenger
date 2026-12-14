namespace LanMessenger.App.Services;

/// <summary>
/// Copies pasted files and folders into a folder of our own before they become attachments, so a send
/// never points at (or depends on) the user's original path. One instance per chat; disposing it
/// removes every staged copy.
/// </summary>
public sealed class AttachmentStaging : IDisposable
{
    private readonly string _root;

    public AttachmentStaging(string? root = null) =>
        _root = root ?? Path.Combine(Path.GetTempPath(), "LanMessenger", "pasted", Guid.NewGuid().ToString("N"));

    public string Root => _root;

    /// <summary>Copies each existing path in; returns the staged paths, in the same order.</summary>
    public IReadOnlyList<string> Stage(IReadOnlyList<string> sources)
    {
        var staged = new List<string>(sources.Count);
        foreach (var source in sources)
        {
            if (!File.Exists(source) && !Directory.Exists(source))
                continue;

            Directory.CreateDirectory(_root);
            var target = Path.Combine(_root, UniqueName(Path.GetFileName(Path.TrimEndingDirectorySeparator(source))));
            if (Directory.Exists(source))
                CopyDirectory(source, target);
            else
                File.Copy(source, target);
            staged.Add(target);
        }
        return staged;
    }

    /// <summary>True when this path is one of our staged copies, never one of the user's files.</summary>
    public bool Owns(string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Deletes one staged copy (a chip was removed before sending).</summary>
    public void Remove(string path)
    {
        try
        {
            if (!Owns(path))
                return;
            if (Directory.Exists(path))
                Directory.Delete(path, true);
            else
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string UniqueName(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        var candidate = name;
        for (var n = 2; Exists(candidate); n++)
            candidate = $"{stem} ({n}){extension}";
        return candidate;

        bool Exists(string candidate) =>
            File.Exists(Path.Combine(_root, candidate)) || Directory.Exists(Path.Combine(_root, candidate));
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
    }
}

using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LanMessenger.App.ViewModels;

/// <summary>One staged file or folder in the compose box, removable until Send.</summary>
public partial class AttachmentChip : ObservableObject
{
    public AttachmentChip(string path, bool isFolder)
    {
        Path = path;
        _isFolder = isFolder;
    }

    public string Path { get; }

    [ObservableProperty]
    private bool _isFolder;

    public string Label =>
        (IsFolder ? "📁 " : "") +
        System.IO.Path.GetFileName(Path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));

    public string Detail => IsFolder ? "Folder" : FormatBytes(new FileInfo(Path).Length);

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB"
    };
}

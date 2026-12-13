using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Messenger.App.Services;
using Messenger.Core.Hosting;

namespace Messenger.App.ViewModels;

public partial class TransferViewModel : ObservableObject
{
    private readonly IChatService _chat;
    private readonly IFileLauncher _launcher;

    public TransferViewModel(IChatService chat, Guid transferId, string title, string peerName, string peerNodeId,
        bool incoming, DateTimeOffset timestamp, IFileLauncher? launcher = null)
    {
        _chat = chat;
        _launcher = launcher ?? new PlatformFileLauncher();
        TransferId = transferId;
        Title = title;
        PeerName = peerName;
        PeerNodeId = peerNodeId;
        IsIncoming = incoming;
        Timestamp = timestamp;
        _state = incoming ? "offered" : "offered";
    }

    public Guid TransferId { get; }
    public string Title { get; }
    public string PeerName { get; }
    public string PeerNodeId { get; }
    public bool IsIncoming { get; }

    /// <summary>Who the timeline says sent it: a received transfer names the peer, a sent one says You.</summary>
    public string Sender => IsIncoming ? PeerName : "You";

    public DateTimeOffset Timestamp { get; }

    [ObservableProperty]
    private Avalonia.Media.IImage? _thumbnail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    [NotifyPropertyChangedFor(nameof(IsOfferPending))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(CanShowInFolder))]
    [NotifyPropertyChangedFor(nameof(SavedFileMissing))]
    private string _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyPropertyChangedFor(nameof(SizeLabel))]
    private long _bytesTransferred;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyPropertyChangedFor(nameof(SizeLabel))]
    private long _totalBytes;

    [ObservableProperty]
    private string? _fileName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedPath))]
    [NotifyPropertyChangedFor(nameof(CanShowInFolder))]
    [NotifyPropertyChangedFor(nameof(SavedFileMissing))]
    private string? _savedPath;

    partial void OnSavedPathChanged(string? value) => LoadThumbnail(value);

    /// <summary>Small image preview for picture transfers; decoded off the UI thread.</summary>
    private async void LoadThumbnail(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;
        if (!new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" }.Contains(Path.GetExtension(path).ToLowerInvariant()))
            return;
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes);
                return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 160);
            });
            Thumbnail = bitmap;
        }
        catch { /* a broken image keeps the plain file row */ }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasSavedPath => !string.IsNullOrEmpty(SavedPath);

    // A single file is saved as that file, a folder transfer as its folder: both are real.
    private bool SavedPathExists => HasSavedPath && (File.Exists(SavedPath) || Directory.Exists(SavedPath));

    public bool CanShowInFolder => IsIncoming && State == "completed" && SavedPathExists;
    public bool SavedFileMissing => IsIncoming && State == "completed" && HasSavedPath && !SavedPathExists;
    public double Progress => TotalBytes <= 0 ? 0 : Math.Clamp((double)BytesTransferred / TotalBytes * 100, 0, 100);
    public bool IsOfferPending => IsIncoming && State == "offered";
    public bool CanCancel => IsIncoming && State is "offered" or "downloading";
    public bool CanResume => IsIncoming && State is "cancelled" or "failed";
    public string StateLabel => State switch
    {
        "offered" => IsIncoming ? "Waiting for your answer" : "Offered",
        "accepted" => "Accepted",
        "declined" => "Declined",
        "downloading" => "Downloading",
        "completed" => "Completed",
        "skipped" => "Skipped",
        "cancelled" => "Cancelled",
        "failed" => "Failed",
        _ => State
    };

    public string SizeLabel => TotalBytes > 0
        ? $"{FormatBytes(BytesTransferred)} / {FormatBytes(TotalBytes)}"
        : "";

    [RelayCommand]
    private void ShowSavedPathInFolder()
    {
        if (HasSavedPath)
            _launcher.ShowInFolder(SavedPath!);
    }

    [RelayCommand]
    private async Task AcceptAsync()
    {
        State = "downloading";
        // The hub connect and the answer run off the UI thread: an unreachable or slow sender must
        // not freeze the window while the transfer starts. Only the state update above touches the UI.
        await Task.Run(() => _chat.AcceptFileOfferAsync(TransferId));
    }

    [RelayCommand]
    private async Task RejectAsync()
    {
        State = "declined";
        await _chat.RejectFileOfferAsync(TransferId);
    }

    [RelayCommand]
    private async Task ResumeAsync()
    {
        await _chat.ResumeTransferAsync(TransferId);
        State = "downloading";
    }

    [RelayCommand]
    private void Cancel()
    {
        _chat.CancelTransfer(TransferId);
        State = "cancelled";
    }

    private static string FormatBytes(long value)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = value;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{size:0.#} {units[unit]}");
    }
}

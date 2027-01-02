using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LanMessenger.App.Services;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Transfers;

namespace LanMessenger.App.ViewModels;

public partial class TransferViewModel : ObservableObject
{
    private readonly IChatService _chat;
    private readonly IFileLauncher _launcher;
    private readonly INicknameStore? _nicknames;
    private readonly Func<string, string?>? _currentName;

    public TransferViewModel(IChatService chat, Guid transferId, string title, string peerName, string peerNodeId,
        bool incoming, DateTimeOffset timestamp, IFileLauncher? launcher = null, INicknameStore? nicknames = null,
        Func<string, string?>? currentName = null)
    {
        _chat = chat;
        _launcher = launcher ?? new PlatformFileLauncher();
        _nicknames = nicknames;
        _currentName = currentName;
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
    public string Sender => IsIncoming
        ? _nicknames?.GetNickname(PeerNodeId) ?? _currentName?.Invoke(PeerNodeId) ?? PeerName
        : "You";

    /// <summary>Re-reads the name after the peer changed it, or after a nickname was set or cleared.</summary>
    public void RefreshSender() => OnPropertyChanged(nameof(Sender));

    public DateTimeOffset Timestamp { get; }

    /// <summary>Local wall-clock time on the card, as on message bubbles.</summary>
    public string Time => Timestamp.ToLocalTime().ToString("HH:mm");

    [ObservableProperty]
    private Avalonia.Media.IImage? _thumbnail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    [NotifyPropertyChangedFor(nameof(IsOfferPending))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(CanCancelOutgoing))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(CanRetryOutgoing))]
    [NotifyPropertyChangedFor(nameof(CanShowInFolder))]
    [NotifyPropertyChangedFor(nameof(SavedFileMissing))]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyPropertyChangedFor(nameof(SizeLabel))]
    [NotifyPropertyChangedFor(nameof(PercentLabel))]
    private long _bytesTransferred;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyPropertyChangedFor(nameof(SizeLabel))]
    [NotifyPropertyChangedFor(nameof(PercentLabel))]
    private long _totalBytes;

    [ObservableProperty]
    private string? _fileName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedPath))]
    [NotifyPropertyChangedFor(nameof(CanShowInFolder))]
    [NotifyPropertyChangedFor(nameof(SavedFileMissing))]
    private string? _savedPath;

    partial void OnSavedPathChanged(string? value) => LoadThumbnail(value);

    /// <summary>
    /// Small image preview for picture transfers. The file is read into memory and closed before the
    /// decode runs off the UI thread, so no handle is held that would block deleting the image.
    /// </summary>
    private async void LoadThumbnail(string? path)
    {
        var bytes = ImagePreview.ReadBytes(path);
        if (bytes is null)
            return;
        try
        {
            var bitmap = await Task.Run(() => ImagePreview.Decode(bytes));
            if (bitmap is not null)
                Thumbnail = bitmap;
        }
        catch { /* a broken image keeps the plain file row */ }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string? _error;

    private bool IsCancelled => State is "cancelled" or "cancelledBySender" or "cancelledByReceiver";

    /// <summary>Something went wrong: shown in red. A cancel is somebody's decision, not an error.</summary>
    public bool HasError => !string.IsNullOrEmpty(Error) && !IsCancelled;

    /// <summary>Who cancelled, in the normal colour, unless the state at the top right already says it.</summary>
    public bool HasNotice => !string.IsNullOrEmpty(Error) && IsCancelled && Error != StateLabel;
    public bool HasSavedPath => !string.IsNullOrEmpty(SavedPath);

    // A single file is saved as that file, a folder transfer as its folder: both are real.
    private bool SavedPathExists => HasSavedPath && (File.Exists(SavedPath) || Directory.Exists(SavedPath));

    public bool CanShowInFolder => IsIncoming && State == "completed" && SavedPathExists;
    public bool SavedFileMissing => IsIncoming && State == "completed" && HasSavedPath && !SavedPathExists;

    /// <summary>Looks again whether the received file is still there; nothing reports a deleted file.</summary>
    public void RefreshSavedFile()
    {
        if (!IsIncoming || State != "completed" || !HasSavedPath)
            return;
        OnPropertyChanged(nameof(CanShowInFolder));
        OnPropertyChanged(nameof(SavedFileMissing));
    }

    public double Progress => TotalBytes <= 0 ? 0 : Math.Clamp((double)BytesTransferred / TotalBytes * 100, 0, 100);
    public bool IsOfferPending => IsIncoming && State == "offered";
    public bool CanCancel => IsIncoming && State is "connecting" or "downloading" or "accepted";
    /// <summary>Outgoing items can be pulled back while offered, accepted or in progress.</summary>
    public bool CanCancelOutgoing => !IsIncoming && State is "offered" or "connecting" or "accepted" or "downloading";
    /// <summary>A download can resume after it failed or the receiver cancelled it themselves —
    /// not after the sender pulled the offer back ("Cancelled by the sender") or it was declined.</summary>
    public bool CanResume => IsIncoming && State is "cancelled" or "failed";
    /// <summary>An offer that never reached the peer can be sent again. After a failed download it is
    /// the receiver who resumes.</summary>
    public bool CanRetryOutgoing => !IsIncoming && State == TransferStates.Undelivered;
    public string StateLabel => State switch
    {
        "offered" => IsIncoming ? "Waiting for your answer" : "Offered",
        "accepted" => "Accepted",
        "connecting" => "Connecting",
        "declined" => "Declined",
        "downloading" => "Downloading",
        "completed" => "Completed",
        "skipped" => "Skipped",
        "cancelled" => "Cancelled",
        "cancelledByReceiver" => "Cancelled by the receiver",
        "cancelledBySender" => "Cancelled by the sender",
        "failed" => "Failed",
        TransferStates.Undelivered => "Not delivered",
        TransferStates.Expired => "Expired",
        TransferStates.Gone => "No longer available",
        TransferStates.Interrupted => "Interrupted",
        TransferStates.Unknown => "Result unknown",
        _ => State
    };

    public string SizeLabel => TotalBytes > 0
        ? $"{FormatBytes(BytesTransferred)} / {FormatBytes(TotalBytes)}"
        : "";

    /// <summary>Right-aligned percentage beside the byte count; a fixed width keeps the row still.</summary>
    public string PercentLabel => TotalBytes > 0 ? $"{Progress:0}%" : "";

    [RelayCommand]
    private void ShowSavedPathInFolder()
    {
        if (HasSavedPath)
            _launcher.ShowInFolder(SavedPath!);
        RefreshSavedFile();
    }

    [RelayCommand]
    private async Task AcceptAsync()
    {
        State = TransferStates.Downloading;
        // The hub connect and the answer run off the UI thread: an unreachable or slow sender must
        // not freeze the window while the transfer starts. Only the state update above touches the UI.
        var outcome = await Task.Run(() => _chat.TryAcceptFileOfferAsync(TransferId));
        if (outcome != TransferStartOutcome.Started)
            ApplyStartOutcome(outcome, previous: TransferStates.Offered);
    }

    /// <summary>
    /// A transfer that could not start says so on the card instead of sitting at "Downloading 0%".
    /// An offer that is gone is closed for good (the core saves it); a sender that is only offline
    /// leaves the offer pending, so the card keeps its Accept/Reject (or Resume) button.
    /// </summary>
    private void ApplyStartOutcome(TransferStartOutcome outcome, string previous)
    {
        switch (outcome)
        {
            case TransferStartOutcome.OfferGone:
                State = TransferStates.Gone;
                Error = null;
                break;
            case TransferStartOutcome.SenderOffline:
                State = previous;
                Error = "Sender is offline";
                break;
        }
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
        var previous = State;
        var outcome = await Task.Run(() => _chat.TryResumeTransferAsync(TransferId));
        if (outcome == TransferStartOutcome.Started)
            State = TransferStates.Downloading;
        else
            ApplyStartOutcome(outcome, previous);
    }

    [RelayCommand]
    private void Cancel()
    {
        _chat.CancelTransfer(TransferId);
        State = "cancelled";
    }

    /// <summary>Sender-side cancel: asks the core to pull the offer back, then marks the card cancelled.</summary>
    [RelayCommand]
    private async Task CancelOutgoingAsync()
    {
        await _chat.CancelOutgoingTransferAsync(TransferId);
        State = "cancelled";
    }

    /// <summary>Sends an undelivered offer again with the same transfer id and a new lifetime.</summary>
    [RelayCommand]
    private async Task RetryOutgoingAsync()
    {
        if (!CanRetryOutgoing)
            return;
        // The source check and the connect leave the UI thread. The core reports "offered", or
        // "undelivered" with the reason, so the card never claims an offer that did not arrive.
        await Task.Run(() => _chat.RetryFileOfferAsync(TransferId));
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

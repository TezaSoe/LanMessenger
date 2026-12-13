using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Messenger.Core.Hosting;

namespace Messenger.App.ViewModels;

public partial class TransferViewModel : ObservableObject
{
    private readonly IChatService _chat;

    public TransferViewModel(IChatService chat, Guid transferId, string title, string peerName, bool incoming)
    {
        _chat = chat;
        TransferId = transferId;
        Title = title;
        PeerName = peerName;
        IsIncoming = incoming;
        _state = incoming ? "offered" : "offered";
    }

    public Guid TransferId { get; }
    public string Title { get; }
    public string PeerName { get; }
    public bool IsIncoming { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    [NotifyPropertyChangedFor(nameof(IsOfferPending))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    private string _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    private long _bytesTransferred;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyPropertyChangedFor(nameof(SizeLabel))]
    private long _totalBytes;

    [ObservableProperty]
    private string? _fileName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);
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
        "cancelled" => "Cancelled",
        "failed" => "Failed",
        _ => State
    };

    public string SizeLabel => TotalBytes > 0
        ? $"{FormatBytes(BytesTransferred)} / {FormatBytes(TotalBytes)}"
        : "";

    [RelayCommand]
    private async Task AcceptAsync()
    {
        State = "downloading";
        await _chat.AcceptFileOfferAsync(TransferId);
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

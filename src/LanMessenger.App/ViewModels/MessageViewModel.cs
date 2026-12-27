using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;

namespace LanMessenger.App.ViewModels;

public partial class MessageViewModel : ObservableObject
{
    private readonly IChatService _chat;
    private readonly INicknameStore? _nicknames;
    private readonly Func<string, string?>? _currentName;

    public MessageViewModel(ChatMessage message, IChatService chat, INicknameStore? nicknames = null,
        Func<string, string?>? currentName = null)
    {
        Model = message;
        _chat = chat;
        _nicknames = nicknames;
        _currentName = currentName;
        _state = message.State;
    }

    public ChatMessage Model { get; }
    public Guid Id => Model.Id;
    public string PeerNodeId => Model.PeerNodeId;
    public string Text => Model.Text;
    public bool IsIncoming => Model.IsIncoming;
    public bool IsOutgoing => !Model.IsIncoming;

    /// <summary>The nickname, else the peer's name now, else the name saved with the message.</summary>
    public string Sender => IsIncoming
        ? _nicknames?.GetNickname(PeerNodeId) ?? _currentName?.Invoke(PeerNodeId) ?? Model.PeerName
        : "You";

    /// <summary>Re-reads the name after the peer changed it, or after a nickname was set or cleared.</summary>
    public void RefreshSender() => OnPropertyChanged(nameof(Sender));
    public string Time => Model.TimestampUtc.ToLocalTime().ToString("HH:mm");
    public DateTime LocalDate => Model.TimestampUtc.ToLocalTime().Date;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    private MessageState _state;

    /// <summary>Why the message failed, shown under the status when there is one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailure))]
    private string? _failure;

    public bool HasFailure => !string.IsNullOrEmpty(Failure);

    public bool IsFailed => State == MessageState.Failed;

    public bool CanRetry => IsFailed && IsOutgoing;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private async Task RetryAsync() => await _chat.RetryMessageAsync(Id);

    public string StatusText => State switch
    {
        MessageState.Pending => "Queued",
        MessageState.Sent => "Sent",
        MessageState.Delivered => "Delivered",
        MessageState.Read => "Read",
        MessageState.Failed => "Failed",
        _ => ""
    };
}

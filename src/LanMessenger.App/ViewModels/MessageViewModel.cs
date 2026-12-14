using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Models;

namespace LanMessenger.App.ViewModels;

public partial class MessageViewModel : ObservableObject
{
    private readonly IChatService _chat;

    public MessageViewModel(ChatMessage message, IChatService chat)
    {
        Model = message;
        _chat = chat;
        _state = message.State;
    }

    public ChatMessage Model { get; }
    public Guid Id => Model.Id;
    public string PeerNodeId => Model.PeerNodeId;
    public string Text => Model.Text;
    public bool IsIncoming => Model.IsIncoming;
    public bool IsOutgoing => !Model.IsIncoming;
    public string Sender => IsIncoming ? Model.PeerName : "You";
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

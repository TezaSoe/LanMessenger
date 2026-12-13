using CommunityToolkit.Mvvm.ComponentModel;
using Messenger.Core.Models;

namespace Messenger.App.ViewModels;

public partial class MessageViewModel : ObservableObject
{
    public MessageViewModel(ChatMessage message)
    {
        Model = message;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    private MessageState _state;

    public bool IsFailed => State == MessageState.Failed;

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

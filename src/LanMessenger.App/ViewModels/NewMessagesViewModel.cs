using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LanMessenger.App.ViewModels;

/// <summary>
/// The one "New messages" popup: a row per sender with unread messages, newest first. Rows are
/// removed when the sender's messages are read by any path, and the popup closes with the last row.
/// </summary>
public partial class NewMessagesViewModel : ObservableObject
{
    public NewMessagesViewModel()
    {
        Rows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsSimpleLayout));
            OnPropertyChanged(nameof(IsListLayout));
            OnPropertyChanged(nameof(SimpleRow));
            OnPropertyChanged(nameof(Title));
        };
    }

    /// <summary>Rows ordered newest first.</summary>
    public ObservableCollection<NewMessageRowViewModel> Rows { get; } = [];

    /// <summary>Raised with the sender's node id when a row's Open button is pressed.</summary>
    public event EventHandler<string>? OpenRequested;

    /// <summary>Raised after every new message or file offer that should be on screen in the popup.</summary>
    public event EventHandler? Announced;

    /// <summary>One sender: the simple layout the popup has always had.</summary>
    public bool IsSimpleLayout => Rows.Count == 1;

    public bool IsListLayout => Rows.Count > 1;

    public NewMessageRowViewModel? SimpleRow => Rows.Count == 1 ? Rows[0] : null;

    public string Title => Rows.Count > 1 ? $"New messages ({Rows.Count})" : "New message";

    /// <summary>
    /// Adds a sender's row or refreshes it and moves it to the top when a newer message arrives.
    /// A row's count is the sender's unread count, so repeated messages do not double-count.
    /// </summary>
    public NewMessageRowViewModel Show(string nodeId, string sender, string latestText, int unreadCount)
    {
        var row = Rows.FirstOrDefault(r => r.NodeId == nodeId);
        if (row is null)
        {
            row = new NewMessageRowViewModel(nodeId, sender, latestText, unreadCount, RequestOpen);
            Rows.Insert(0, row);
        }
        else
        {
            row.Sender = sender;
            row.LatestText = latestText;
            row.Count = unreadCount;
            // Move, not remove and insert: an empty list, even for a moment, closes the popup.
            var index = Rows.IndexOf(row);
            if (index > 0)
                Rows.Move(index, 0);
        }

        Announced?.Invoke(this, EventArgs.Empty);
        return row;
    }

    /// <summary>Drops a sender's row because their messages are now read. False when there was none.</summary>
    public bool Remove(string nodeId)
    {
        var row = Rows.FirstOrDefault(r => r.NodeId == nodeId);
        return row is not null && Rows.Remove(row);
    }

    /// <summary>Updates the name shown on a sender's row after a local nickname changes.</summary>
    public void Rename(string nodeId, string sender)
    {
        var row = Rows.FirstOrDefault(r => r.NodeId == nodeId);
        if (row is not null)
            row.Sender = sender;
    }

    /// <summary>Closes the popup without touching the unread badges.</summary>
    public void Dismiss() => Rows.Clear();

    [RelayCommand]
    private void DismissAll() => Dismiss();

    private void RequestOpen(NewMessageRowViewModel row)
    {
        Rows.Remove(row);
        OpenRequested?.Invoke(this, row.NodeId);
    }
}

/// <summary>One sender in the "New messages" popup.</summary>
public partial class NewMessageRowViewModel : ObservableObject
{
    private readonly Action<NewMessageRowViewModel> _open;

    public NewMessageRowViewModel(string nodeId, string sender, string latestText, int count,
        Action<NewMessageRowViewModel> open)
    {
        NodeId = nodeId;
        _sender = sender;
        _latestText = latestText;
        _count = count;
        _open = open;
    }

    public string NodeId { get; }

    [ObservableProperty] private string _sender;

    [ObservableProperty] private string _latestText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private int _count;

    public string Summary => Count == 1 ? "1 new message" : $"{Count} new messages";

    [RelayCommand]
    private void Open() => _open(this);
}

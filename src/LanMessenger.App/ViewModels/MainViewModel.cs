using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LanMessenger.App.Services;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;

namespace LanMessenger.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IChatService _chat;
    private readonly IFileLauncher _launcher;
    private readonly Dictionary<string, PeerViewModel> _peerIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, MessageViewModel> _messageIndex = new();
    private readonly Dictionary<Guid, TransferViewModel> _transferIndex = new();

    public MainViewModel(IChatService chat, AppSettings settings, IFileLauncher? launcher = null)
    {
        _chat = chat;
        _launcher = launcher ?? new PlatformFileLauncher();
        Settings = settings;

        _chat.PeerChanged += OnPeerChanged;
        _chat.MessageReceived += OnMessageReceived;
        _chat.MessageStateChanged += OnMessageStateChanged;
        _chat.FileOfferReceived += OnFileOfferReceived;
        _chat.TransferProgressChanged += OnTransferProgressChanged;
        NewMessages.OpenRequested += (_, nodeId) => OpenConversation(nodeId);

        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowEmptyConversation));
        Peers.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoPeers));
    }

    public AppSettings Settings { get; }
    public IChatService Chat => _chat;
    public ObservableCollection<PeerViewModel> Peers { get; } = [];
    public ObservableCollection<object> Timeline { get; } = [];
    public ObservableCollection<MessageViewModel> Messages { get; } = [];
    public ObservableCollection<TransferViewModel> Transfers { get; } = [];

    public event EventHandler<ChatMessage>? IncomingMessage;

    /// <summary>The single "New messages" popup; empty means no popup is shown.</summary>
    public NewMessagesViewModel NewMessages { get; } = new();

    /// <summary>
    /// True while the main window is the focused window. Read receipts depend on it: a message is
    /// only "Read" when its conversation is on screen and the window has the user's attention.
    /// </summary>
    public bool IsWindowActive { get; private set; }

    /// <summary>The window reports focus here (Activated/Deactivated, and while a dialog holds focus).</summary>
    public void SetWindowActive(bool active)
    {
        IsWindowActive = active;
        if (active)
            MarkConversationRead();
    }

    /// <summary>Sends the read receipt for the open conversation, but only while it is really being read.</summary>
    public void MarkConversationRead()
    {
        if (!IsWindowActive || SelectedPeer is not { } peer)
            return;
        peer.Unread = 0;
        NewMessages.Remove(peer.NodeId);
        _ = _chat.MarkIncomingReadAsync(peer.NodeId);
    }

    /// <summary>
    /// Opens a sender's conversation from the popup. Open means the user is looking at it now, so the
    /// conversation is selected, its row goes, and — while the window has not gained focus yet — it is
    /// marked read here. Selecting it already marks it read once the window is active.
    /// </summary>
    public void OpenConversation(string nodeId)
    {
        if (!_peerIndex.TryGetValue(nodeId, out var peer))
            return;
        var wasActive = IsWindowActive;
        if (SelectedPeer != peer)
            SelectedPeer = peer;
        NewMessages.Remove(peer.NodeId);
        if (wasActive)
            return;
        peer.Unread = 0;
        _ = _chat.MarkIncomingReadAsync(peer.NodeId);
    }

    public string SelfName => _chat.Self.UserName;
    public string SelfDetail => $"{_chat.Self.HostName} · {_chat.Self.Os}";
    public string Version => $"v{_chat.Self.AppVersion}";

    public IReadOnlyList<string> PeerSortOptions { get; } = ["Name", "Host", "OS", "Unread"];

    [ObservableProperty]
    private PeerViewModel? _selectedPeer;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _composeText = "";

    [ObservableProperty]
    private string _statusText = "Starting…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateNotice))]
    private string _updateNotice = "";

    public bool HasUpdateNotice => !string.IsNullOrWhiteSpace(UpdateNotice);

    [ObservableProperty]
    private bool _hasTransfers;

    [ObservableProperty]
    private string _peerSort = "Name";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDirectionGlyph))]
    private bool _sortDescending;

    public string SortDirectionGlyph => SortDescending ? "↓" : "↑";

    public string ConversationTitle => SelectedPeer?.Name ?? "Select a peer";
    public bool HasConversation => SelectedPeer is not null;
    public bool HasPeers => Peers.Count > 0;
    public bool HasNoPeers => Peers.Count == 0;
    public bool ShowEmptyConversation => HasConversation && Timeline.Count == 0;

    /// <summary>The peers the next message or file will go to, shown as the To: line.</summary>
    public string ToLine
    {
        get
        {
            var ticked = Peers.Where(p => p.IsSelected).Select(p => p.Name).ToList();
            if (ticked.Count > 0)
                return "To: " + string.Join(", ", ticked);
            return SelectedPeer is { } peer ? $"To: {peer.Name}" : "To: (select a peer)";
        }
    }

    public Task InitializeAsync()
    {
        OnUi(() =>
        {
            RefreshPeers();
            SelectedPeer ??= Peers.FirstOrDefault();
            UpdateStatus();
        });
        return Task.CompletedTask;
    }

    private bool CanSend() => !string.IsNullOrWhiteSpace(ComposeText) && HasRecipients();

    private bool HasRecipients() => Peers.Any(p => p.IsSelected) || SelectedPeer is not null;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        var recipients = Peers.Where(p => p.IsSelected).Select(p => p.NodeId).ToList();
        if (recipients.Count == 0 && SelectedPeer is not null)
            recipients.Add(SelectedPeer.NodeId);
        if (recipients.Count == 0)
            return;

        var text = ComposeText;
        ComposeText = "";
        var sent = await _chat.SendTextAsync(recipients, text);
        OnUi(() =>
        {
            foreach (var message in sent)
            {
                if (SelectedPeer is { } peer && message.PeerNodeId == peer.NodeId)
                    AddOrUpdateMessage(message);
            }
            UpdateStatus();
        });
    }

    [RelayCommand]
    private async Task RetryPendingAsync()
    {
        await _chat.RetryPendingAsync();
        StatusText = "Retrying queued messages…";
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        StatusText = "Refreshing peers…";
        await _chat.RefreshPeersAsync();
        OnUi(() =>
        {
            RefreshPeers();
            UpdateStatus();
        });
    }

    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;

    partial void OnPeerSortChanged(string value) => ApplyPeerSort();

    partial void OnSortDescendingChanged(bool value) => ApplyPeerSort();

    private void ApplyPeerSort()
    {
        if (Peers.Count < 2)
            return;

        Comparison<PeerViewModel> compare = PeerSort switch
        {
            "Host" => (a, b) => string.Compare(a.HostName, b.HostName, StringComparison.CurrentCultureIgnoreCase),
            "OS" => (a, b) => string.Compare(a.Os, b.Os, StringComparison.CurrentCultureIgnoreCase),
            "Unread" => (a, b) => a.Unread.CompareTo(b.Unread),
            _ => (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)
        };

        var sorted = Peers.ToList();
        sorted.Sort(compare);
        if (SortDescending)
            sorted.Reverse();

        var selected = SelectedPeer;
        for (var target = 0; target < sorted.Count; target++)
        {
            var current = Peers.IndexOf(sorted[target]);
            if (current != target)
                Peers.Move(current, target);
        }

        if (selected is not null && SelectedPeer != selected)
            SelectedPeer = selected;
    }

    [RelayCommand]
    private void ToggleRecipient(PeerViewModel peer)
    {
        peer.IsSelected = !peer.IsSelected;
        OnPropertyChanged(nameof(ToLine));
    }

    public async Task SendFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return;
        var recipients = Peers.Where(p => p.IsSelected).Select(p => p.NodeId).ToList();
        if (recipients.Count == 0 && SelectedPeer is not null)
            recipients.Add(SelectedPeer.NodeId);
        if (recipients.Count == 0)
        {
            StatusText = "Select a peer before sending files.";
            return;
        }

        StatusText = $"Offering {paths.Count} item(s)…";
        await _chat.SendFilesAsync(recipients, paths);
        StatusText = "File offer sent.";
    }

    private void OnPeerChanged(object? sender, PeerChange change) => OnUi(() =>
    {
        if (change.Removed)
        {
            if (_peerIndex.Remove(change.Peer.NodeId, out var removed))
                Peers.Remove(removed);
            if (SelectedPeer is null || SelectedPeer.NodeId == change.Peer.NodeId)
                SelectedPeer = null;
        }
        else if (_peerIndex.TryGetValue(change.Peer.NodeId, out var existing))
        {
            existing.Peer = change.Peer;
        }
        else
        {
            var added = new PeerViewModel(change.Peer);
            added.PropertyChanged += OnPeerPropertyChanged;
            _peerIndex[change.Peer.NodeId] = added;
            Peers.Add(added);
        }

        ApplyPeerSort();
        OnPropertyChanged(nameof(HasPeers));
        SendCommand.NotifyCanExecuteChanged();
        UpdateStatus();
    });

    private void OnPeerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PeerViewModel.Unread) && PeerSort == "Unread")
            ApplyPeerSort();
    }

    private void OnMessageReceived(object? sender, ChatMessage message) => OnUi(() =>
    {
        var isCurrent = SelectedPeer is { } peer && peer.NodeId == message.PeerNodeId;
        if (isCurrent)
        {
            AddOrUpdateMessage(message);
            if (IsWindowActive)
                MarkConversationRead();
            else if (_peerIndex.TryGetValue(message.PeerNodeId, out var waitingPeer))
                waitingPeer.Unread++;
        }
        else if (_peerIndex.TryGetValue(message.PeerNodeId, out var peerVm))
        {
            peerVm.Unread++;
        }

        // Suppressed only when the sender's conversation is on screen in the focused window: that
        // message is already read and there is nothing to announce. Otherwise the single popup gets a
        // row for the sender, refreshed and moved to the top.
        if (!(isCurrent && IsWindowActive) && _chat.Settings.ShowMessagePopups &&
            _peerIndex.TryGetValue(message.PeerNodeId, out var sender))
        {
            NewMessages.Show(sender.NodeId, sender.Name, message.Text, sender.Unread);
        }

        IncomingMessage?.Invoke(this, message);
    });

    private void OnMessageStateChanged(object? sender, MessageStateChanged change) => OnUi(() =>
    {
        if (_messageIndex.TryGetValue(change.MessageId, out var message))
        {
            message.State = change.State;
            message.Failure = change.State == MessageState.Failed ? change.Reason : null;
            if (message.Failure is not null)
                StatusText = message.Failure;
            if (change.State == MessageState.Read && _peerIndex.TryGetValue(change.PeerNodeId, out var peer))
                peer.Unread = 0;
        }
    });

    private void OnFileOfferReceived(object? sender, FileOfferDto offer) => OnUi(() =>
    {
        if (_transferIndex.ContainsKey(offer.TransferId))
            return;
        var transfer = new TransferViewModel(_chat, offer.TransferId, offer.Title, offer.FromName, offer.FromNodeId,
            incoming: true, DateTimeOffset.Now, _launcher)
        {
            TotalBytes = offer.TotalBytes
        };
        _transferIndex[offer.TransferId] = transfer;
        Transfers.Insert(0, transfer);
        HasTransfers = true;
        if (SelectedPeer is { } peer && peer.NodeId == offer.FromNodeId)
            AddTransferToTimeline(transfer);
        OnPropertyChanged(nameof(ToLine));
        StatusText = $"{offer.FromName} offers “{offer.Title}”";
    });

    private void OnTransferProgressChanged(object? sender, TransferProgress progress) => OnUi(() =>
    {
        if (!_transferIndex.TryGetValue(progress.TransferId, out var transfer))
        {
            transfer = new TransferViewModel(_chat, progress.TransferId, progress.FileName, progress.PeerName,
                progress.PeerNodeId, progress.IsIncoming, DateTimeOffset.Now, _launcher)
            {
                TotalBytes = progress.TotalBytes
            };
            _transferIndex[progress.TransferId] = transfer;
            Transfers.Insert(0, transfer);
            HasTransfers = true;
            if (SelectedPeer is { } current && current.NodeId == transfer.PeerNodeId)
                AddTransferToTimeline(transfer);
        }

        transfer.TotalBytes = progress.TotalBytes > 0 ? progress.TotalBytes : transfer.TotalBytes;
        transfer.BytesTransferred = progress.State == "completed"
            ? transfer.TotalBytes
            : Math.Clamp(progress.BytesTransferred, 0, Math.Max(transfer.TotalBytes, progress.BytesTransferred));
        if (progress.LocalPath is not null)
            transfer.SavedPath = progress.LocalPath;
        transfer.FileName = progress.FileName;
        transfer.Error = progress.Error;
        if (progress.State == "failed" && !string.IsNullOrEmpty(progress.Error))
            StatusText = progress.Error;
        if (progress.State is "offered" or "accepted" or "declined" or "downloading" or "completed" or "skipped" or "cancelled" or "failed")
            transfer.State = progress.State;
    });

    partial void OnSelectedPeerChanged(PeerViewModel? value)
    {
        OnPropertyChanged(nameof(ConversationTitle));
        OnPropertyChanged(nameof(HasConversation));
        OnPropertyChanged(nameof(ShowEmptyConversation));
        OnPropertyChanged(nameof(ToLine));
        SendCommand.NotifyCanExecuteChanged();
        if (value is not null)
            _ = LoadConversationAsync(value);
    }

    private async Task LoadConversationAsync(PeerViewModel peer)
    {
        var history = await _chat.GetConversationAsync(peer.NodeId);
        var transfers = await _chat.GetTransfersAsync(peer.NodeId);
        OnUi(() =>
        {
            Messages.Clear();
            _messageIndex.Clear();
            Timeline.Clear();
            foreach (var message in history)
                AddOrUpdateMessage(message);
            foreach (var record in transfers)
            {
                if (_transferIndex.TryGetValue(record.Id, out var live))
                    AddTransferToTimeline(live);
                else
                    AddTransferToTimeline(new TransferViewModel(_chat, record.Id, record.Title, record.PeerName,
                        record.PeerNodeId, record.IsIncoming,
                        DateTimeOffset.FromUnixTimeMilliseconds(record.TimestampUnixMs).ToLocalTime(), _launcher)
                    {
                        TotalBytes = record.TotalBytes,
                        BytesTransferred = record.BytesTransferred,
                        State = record.State,
                        Error = record.Error,
                        SavedPath = record.SavedPath
                    });
            }
            OnPropertyChanged(nameof(ShowEmptyConversation));
            // Reading happens only when the conversation is on screen and the window is focused:
            // the receipt goes out now, or when the window is activated with this peer still selected.
            MarkConversationRead();
        });
    }

    private void AddOrUpdateMessage(ChatMessage message)
    {
        if (_messageIndex.TryGetValue(message.Id, out var existing))
        {
            existing.State = message.State;
            return;
        }

        var vm = new MessageViewModel(message, _chat);
        _messageIndex[message.Id] = vm;
        Messages.Add(vm);
        InsertIntoTimeline(vm, message.TimestampUtc);
    }

    private void AddTransferToTimeline(TransferViewModel transfer)
    {
        InsertIntoTimeline(transfer, transfer.Timestamp);
        if (!_transferIndex.ContainsKey(transfer.TransferId))
            _transferIndex[transfer.TransferId] = transfer;
    }

    /// <summary>Keeps the timeline ordered by time; equal timestamps keep insertion order.</summary>
    private void InsertIntoTimeline(object item, DateTimeOffset timestamp)
    {
        var index = Timeline.Count;
        var itemTime = timestamp.ToLocalTime();
        for (var i = Timeline.Count - 1; i >= 0; i--)
        {
            var otherTime = Timeline[i] switch
            {
                MessageViewModel m => m.Model.TimestampUtc.ToLocalTime(),
                TransferViewModel t => t.Timestamp,
                _ => DateTimeOffset.MinValue
            };
            if (otherTime <= itemTime)
            {
                index = i + 1;
                break;
            }
            index = i;
        }
        Timeline.Insert(index, item);
    }

    private void RefreshPeers()
    {
        var current = _chat.Peers.Snapshot;
        foreach (var peer in current)
        {
            if (_peerIndex.TryGetValue(peer.NodeId, out var existing))
            {
                existing.Peer = peer;
                continue;
            }
            var vm = new PeerViewModel(peer);
            _peerIndex[peer.NodeId] = vm;
            Peers.Add(vm);
        }

        foreach (var stale in _peerIndex.Keys.Where(id => current.All(p => p.NodeId != id)).ToList())
        {
            if (_peerIndex.Remove(stale, out var removed))
                Peers.Remove(removed);
        }
        ApplyPeerSort();
        OnPropertyChanged(nameof(HasPeers));
    }

    private void UpdateStatus()
    {
        var count = Peers.Count;
        StatusText = count == 0
            ? $"Searching the LAN… · You are {SelfName} on {SelfDetail} · {Version}"
            : $"{count} peer{(count == 1 ? "" : "s")} online · You are {SelfName} on {SelfDetail} · {Version}";
    }

    /// <summary>Tells the user (once per check) that a newer release exists; the app never self-updates.</summary>
    public void ReportUpdateAvailable(string latestVersion) =>
        UpdateNotice = $"Update available: {latestVersion}";

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }
}

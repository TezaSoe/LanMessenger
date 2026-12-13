using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Messenger.App.Services;
using Messenger.Core;
using Messenger.Core.Hosting;
using Messenger.Core.Hubs;
using Messenger.Core.Models;
using Messenger.Core.Peers;

namespace Messenger.App.ViewModels;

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

        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowEmptyConversation));
        Peers.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoPeers));
    }

    public AppSettings Settings { get; }
    public IChatService Chat => _chat;
    public ObservableCollection<PeerViewModel> Peers { get; } = [];
    public ObservableCollection<MessageViewModel> Messages { get; } = [];
    public ObservableCollection<TransferViewModel> Transfers { get; } = [];

    public event EventHandler<ChatMessage>? IncomingMessage;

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
    public bool ShowEmptyConversation => HasConversation && Messages.Count == 0;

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
    private void ToggleRecipient(PeerViewModel peer) => peer.IsSelected = !peer.IsSelected;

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
            _ = _chat.MarkIncomingReadAsync(message.PeerNodeId);
        }
        else if (_peerIndex.TryGetValue(message.PeerNodeId, out var peerVm))
        {
            peerVm.Unread++;
        }

        IncomingMessage?.Invoke(this, message);
    });

    private void OnMessageStateChanged(object? sender, MessageStateChanged change) => OnUi(() =>
    {
        if (_messageIndex.TryGetValue(change.MessageId, out var message))
        {
            message.State = change.State;
            message.Failure = change.State == MessageState.Failed ? change.Reason : null;
            if (change.State == MessageState.Read && _peerIndex.TryGetValue(change.PeerNodeId, out var peer))
                peer.Unread = 0;
        }
    });

    private void OnFileOfferReceived(object? sender, FileOfferDto offer) => OnUi(() =>
    {
        if (_transferIndex.ContainsKey(offer.TransferId))
            return;
        var transfer = new TransferViewModel(_chat, offer.TransferId, offer.Title, offer.FromName, incoming: true, _launcher)
        {
            TotalBytes = offer.TotalBytes
        };
        _transferIndex[offer.TransferId] = transfer;
        Transfers.Insert(0, transfer);
        HasTransfers = true;
        StatusText = $"{offer.FromName} offers “{offer.Title}”";
    });

    private void OnTransferProgressChanged(object? sender, TransferProgress progress) => OnUi(() =>
    {
        if (!_transferIndex.TryGetValue(progress.TransferId, out var transfer))
        {
            transfer = new TransferViewModel(_chat, progress.TransferId, progress.FileName, progress.PeerName,
                incoming: progress.State is "downloading" or "cancelled", _launcher)
            {
                TotalBytes = progress.TotalBytes
            };
            _transferIndex[progress.TransferId] = transfer;
            Transfers.Insert(0, transfer);
            HasTransfers = true;
        }

        transfer.TotalBytes = progress.TotalBytes > 0 ? progress.TotalBytes : transfer.TotalBytes;
        transfer.BytesTransferred = progress.State == "completed"
            ? transfer.TotalBytes
            : Math.Clamp(progress.BytesTransferred, 0, Math.Max(transfer.TotalBytes, progress.BytesTransferred));
        if (progress.LocalPath is not null)
            transfer.SavedPath = progress.LocalPath;
        transfer.FileName = progress.FileName;
        transfer.Error = progress.Error;
        if (progress.State is "offered" or "accepted" or "declined" or "downloading" or "completed" or "skipped" or "cancelled" or "failed")
            transfer.State = progress.State;
    });

    partial void OnSelectedPeerChanged(PeerViewModel? value)
    {
        OnPropertyChanged(nameof(ConversationTitle));
        OnPropertyChanged(nameof(HasConversation));
        OnPropertyChanged(nameof(ShowEmptyConversation));
        SendCommand.NotifyCanExecuteChanged();
        if (value is not null)
            _ = LoadConversationAsync(value);
    }

    private async Task LoadConversationAsync(PeerViewModel peer)
    {
        var history = await _chat.GetConversationAsync(peer.NodeId);
        OnUi(() =>
        {
            Messages.Clear();
            _messageIndex.Clear();
            foreach (var message in history)
                AddOrUpdateMessage(message);
            peer.Unread = 0;
            _ = _chat.MarkIncomingReadAsync(peer.NodeId);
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
            ? $"Searching the LAN… · You are {SelfName} on {SelfDetail}"
            : $"{count} peer{(count == 1 ? "" : "s")} online · You are {SelfName} on {SelfDetail}";
    }

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }
}

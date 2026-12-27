using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using Microsoft.Extensions.Logging;

namespace LanMessenger.App.ViewModels;

/// <summary>
/// The peer list: online peers, then the offline ones with saved messages, then the ones the user
/// removed. <see cref="Peers"/> holds the online peers only; <see cref="PeerRows"/> is what the list shows.
/// </summary>
public partial class MainViewModel
{
    private readonly IKnownPeerStore? _knownPeers;
    private readonly HashSet<string> _withHistory = new(StringComparer.Ordinal);
    private readonly OfflineHeaderViewModel _offlineHeader = new();
    private readonly HiddenHeaderViewModel _hiddenHeader;
    private bool _syncingRows;
    private bool _clearingRow;

    public ObservableCollection<PeerViewModel> OfflinePeers { get; } = [];
    public ObservableCollection<PeerViewModel> HiddenPeers { get; } = [];

    /// <summary>Peers and captions in display order, as one list so that one item is selected in all of it.</summary>
    public ObservableCollection<object> PeerRows { get; } = [];

    public HiddenHeaderViewModel HiddenHeader => _hiddenHeader;

    public bool ShowSearching => PeerRows.Count == 0;

    /// <summary>
    /// The list's selection. It is not <see cref="SelectedPeer"/> itself, because the list reports "nothing"
    /// each time the selected row is moved, and that must not close the conversation.
    /// </summary>
    public object? SelectedRow
    {
        get => !_clearingRow && SelectedPeer is { } peer && PeerRows.Contains(peer) ? peer : null;
        set
        {
            if (_syncingRows)
                return;
            if (value is null or PeerViewModel)
                SelectedPeer = value as PeerViewModel;
            else
                Avalonia.Threading.Dispatcher.UIThread.Post(RestoreSelectedRow);   // a caption is not a peer
        }
    }

    private void RaiseSelectedRow()
    {
        var outer = _syncingRows;
        _syncingRows = true;
        try
        {
            OnPropertyChanged(nameof(SelectedRow));
        }
        finally
        {
            _syncingRows = outer;
        }
    }

    /// <summary>
    /// Selects the row again after the list dropped its selection. The binding still remembers the same
    /// value and would not publish it a second time, so it is told "nothing" first.
    /// </summary>
    private void RestoreSelectedRow()
    {
        _clearingRow = true;
        RaiseSelectedRow();
        _clearingRow = false;
        RaiseSelectedRow();
    }

    // ---- Who can be written to -------------------------------------------------------------

    private List<PeerViewModel> TickedPeers() =>
        Peers.Concat(OfflinePeers).Concat(HiddenPeers).Where(p => p.IsSelected).ToList();

    /// <summary>The peers this message was meant for that are not on the LAN, by the same rule as Recipients.</summary>
    private List<PeerViewModel> OfflineRecipients()
    {
        var ticked = TickedPeers();
        if (ticked.Count > 0)
            return ticked.Where(p => !p.IsOnline).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return SelectedPeer is { IsOnline: false } open ? [open] : [];
    }

    /// <summary>False while everyone the message would go to is offline: the history can only be read.</summary>
    public bool CanCompose => Recipients.Count > 0 || OfflineRecipients().Count == 0;

    public string ComposeHint => CanCompose ? "Write a message…" : OfflineText();

    private string OfflineText()
    {
        var names = OfflineRecipients().Select(p => p.Name).ToList();
        return names.Count == 1 ? $"{names[0]} is offline" : $"{string.Join(", ", names)} are offline";
    }

    private void NotifyRecipients()
    {
        OnPropertyChanged(nameof(ToLine));
        OnPropertyChanged(nameof(CanCompose));
        OnPropertyChanged(nameof(ComposeHint));
        StopTypingToOthers();
        SendCommand.NotifyCanExecuteChanged();
    }

    // ---- Coming and going ------------------------------------------------------------------

    private PeerViewModel AddToIndex(PeerInfo info, bool online, bool hidden = false)
    {
        var peer = new PeerViewModel(info, _nicknames?.GetNickname(info.NodeId))
        {
            IsOnline = online,
            IsHidden = hidden
        };
        peer.PropertyChanged += OnPeerPropertyChanged;
        _peerIndex[info.NodeId] = peer;
        ListFor(peer).Add(peer);
        return peer;
    }

    private ObservableCollection<PeerViewModel> ListFor(PeerViewModel peer) =>
        peer.IsOnline ? Peers : peer.IsHidden ? HiddenPeers : OfflinePeers;

    /// <summary>Changes where a peer is listed; the row object stays the same, and so does the selection.</summary>
    private void MoveInList(PeerViewModel peer, bool online, bool hidden)
    {
        var from = ListFor(peer);
        peer.IsOnline = online;
        peer.IsHidden = hidden;
        var to = ListFor(peer);
        if (ReferenceEquals(from, to))
            return;
        from.Remove(peer);
        to.Add(peer);
    }

    private void PeerIsOnline(PeerInfo info)
    {
        if (_knownPeers is not null)
            _ = SaveKnownPeersAsync(_knownPeers.SeenAsync(info), report: false);

        if (!_peerIndex.TryGetValue(info.NodeId, out var peer))
        {
            AddToIndex(info, online: true);
            // Written in an earlier session as hidden, but not listed yet: online peers are never hidden.
            Unhide(info.NodeId);
            return;
        }

        var renamed = peer.RealName != info.UserName;
        var returned = !peer.IsOnline;
        var wasHidden = peer.IsHidden;
        peer.Peer = info;
        MoveInList(peer, online: true, hidden: false);
        if (wasHidden)
            Unhide(info.NodeId);
        if (renamed)
            RefreshNames(peer);
        if (!ReferenceEquals(peer, SelectedPeer))
            return;
        // Also ends "(was …)" when its days are over: an online peer announces itself every few seconds.
        OnPropertyChanged(nameof(ConversationTitle));
        // Read while the peer was away: it can get the receipt now.
        if (returned)
            MarkConversationRead();
    }

    private void Unhide(string nodeId)
    {
        if (_knownPeers?.Find(nodeId) is { Hidden: true })
            _ = SaveKnownPeersAsync(_knownPeers.SetHiddenAsync(nodeId, false), report: false);
    }

    private void PeerIsOffline(PeerInfo info)
    {
        if (_knownPeers is not null)
            _ = SaveKnownPeersAsync(_knownPeers.SeenAsync(info, saveNow: true), report: false);
        if (!_peerIndex.TryGetValue(info.NodeId, out var peer))
            return;

        if (_withHistory.Contains(info.NodeId))
        {
            peer.Peer = info;
            MoveInList(peer, online: false, hidden: peer.IsHidden);
            return;
        }

        // Never talked to: there is nothing to open, so it leaves the list.
        ClearTyping(info.NodeId);
        _peerIndex.Remove(info.NodeId);
        peer.PropertyChanged -= OnPeerPropertyChanged;
        ListFor(peer).Remove(peer);
        if (ReferenceEquals(SelectedPeer, peer))
            SelectedPeer = null;
    }

    /// <summary>Remembers that a conversation has content, which keeps the peer listed while it is offline.</summary>
    private void MarkHistory(string nodeId, string name)
    {
        if (nodeId.Length == 0 || nodeId == _chat.Self.NodeId)
            return;
        _withHistory.Add(nodeId);
        if (_peerIndex.TryGetValue(nodeId, out var peer))
        {
            // Something new from a removed peer must be seen, not counted on a row nobody looks at.
            if (peer.IsHidden)
                _ = SetHiddenAsync(peer, false);
            return;
        }
        AddOffline(new HistoryPeer(nodeId, name, _clock.GetUtcNow()));
        RefreshPeerRows();
    }

    private void AddOffline(HistoryPeer saved)
    {
        var known = _knownPeers?.Find(saved.NodeId);
        var name = known is { Name.Length: > 0 } ? known.Name : saved.Name;
        AddToIndex(new PeerInfo
        {
            NodeId = saved.NodeId,
            UserName = name.Length > 0 ? name : "Unknown",
            HostName = known?.HostName ?? "",
            Os = known?.Os ?? "",
            LastSeenUtc = known?.LastSeenUtc ?? saved.LastUtc
        }, online: false, hidden: known?.Hidden == true);
    }

    /// <summary>Lists everyone with saved messages or transfers. Peers that are online already stay online.</summary>
    private async Task LoadOfflinePeersAsync()
    {
        IReadOnlyList<HistoryPeer> saved;
        try
        {
            saved = await _chat.GetHistoryPeersAsync();
            if (_knownPeers is not null)
                await _knownPeers.AddFromHistoryAsync(saved);
        }
        catch (Exception ex)
        {
            // The app is usable without the offline list, and a new message still adds its sender.
            _logger?.LogError(ex, "Offline peers could not be loaded.");
            return;
        }

        OnUi(() =>
        {
            foreach (var peer in saved)
            {
                _withHistory.Add(peer.NodeId);
                if (!_peerIndex.ContainsKey(peer.NodeId))
                    AddOffline(peer);
            }
            RefreshPeerRows();
        });
    }

    // ---- Remove from list / Show in list ---------------------------------------------------

    /// <summary>Hides an offline peer. Its messages stay saved, and it returns by itself when it is online.</summary>
    public async Task RemoveFromListAsync(PeerViewModel peer)
    {
        // It may have come online while the confirmation was open.
        if (peer.IsOnline || peer.IsHidden)
            return;
        peer.IsSelected = false;
        NewMessages.Remove(peer.NodeId);
        if (ReferenceEquals(SelectedPeer, peer))
            SelectedPeer = null;
        await SetHiddenAsync(peer, true);
    }

    public Task ShowInListAsync(PeerViewModel peer) =>
        peer.IsHidden ? SetHiddenAsync(peer, false) : Task.CompletedTask;

    private async Task SetHiddenAsync(PeerViewModel peer, bool hidden)
    {
        MoveInList(peer, peer.IsOnline, hidden);
        RefreshPeerRows();
        if (_knownPeers is not null)
            await SaveKnownPeersAsync(_knownPeers.SetHiddenAsync(peer.NodeId, hidden), report: true);
    }

    private async Task SaveKnownPeersAsync(Task save, bool report)
    {
        try
        {
            await save;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "known-peers.json could not be saved.");
            if (report)
                OnUi(() => StatusText = $"Could not save the peer list: {ex.Message}");
        }
    }

    // ---- Names -----------------------------------------------------------------------------

    /// <summary>The peer's name now; the database keeps the name each message was saved with.</summary>
    private string? CurrentName(string nodeId) =>
        _peerIndex.TryGetValue(nodeId, out var peer) ? peer.RealName : null;

    /// <summary>"Robert (was Bob)" for some days after a rename. A nickname never changes by itself.</summary>
    private string TitleFor(PeerViewModel peer) =>
        !peer.HasNickname && _knownPeers?.FormerName(peer.NodeId) is { } former
            ? $"{peer.Name} (was {former})"
            : peer.Name;

    /// <summary>
    /// Shows a changed name or nickname in every open view, including transfer cards loaded from history:
    /// those are not in the Transfers collection.
    /// </summary>
    private void RefreshNames(PeerViewModel peer)
    {
        foreach (var message in Messages.Where(m => m.PeerNodeId == peer.NodeId))
            message.RefreshSender();
        foreach (var transfer in Transfers.Concat(Timeline.OfType<TransferViewModel>()).Distinct()
                     .Where(t => t.PeerNodeId == peer.NodeId))
            transfer.RefreshSender();
        NewMessages.Rename(peer.NodeId, peer.Name);
        if (ReferenceEquals(peer, SelectedPeer))
            OnPropertyChanged(nameof(ConversationTitle));
        NotifyTypingShown();
        NotifyRecipients();
    }

    // ---- Rows ------------------------------------------------------------------------------

    /// <summary>Sorts the three groups and brings the shown rows in line with them, moving as few as possible.</summary>
    private void RefreshPeerRows()
    {
        Sort(Peers);
        Sort(OfflinePeers);
        Sort(HiddenPeers);
        _hiddenHeader.Count = HiddenPeers.Count;
        if (HiddenPeers.Count == 0)
            _hiddenHeader.IsExpanded = false;

        var rows = new List<object>(Peers);
        if (OfflinePeers.Count > 0)
        {
            rows.Add(_offlineHeader);
            rows.AddRange(OfflinePeers);
        }
        if (HiddenPeers.Count > 0)
        {
            rows.Add(_hiddenHeader);
            if (_hiddenHeader.IsExpanded)
                rows.AddRange(HiddenPeers);
        }
        if (rows.SequenceEqual(PeerRows))
            return;

        _syncingRows = true;
        try
        {
            var wanted = new HashSet<object>(rows);
            for (var i = PeerRows.Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(PeerRows[i]))
                    PeerRows.RemoveAt(i);
            }
            for (var i = 0; i < rows.Count; i++)
            {
                if (i < PeerRows.Count && ReferenceEquals(PeerRows[i], rows[i]))
                    continue;
                var current = PeerRows.IndexOf(rows[i]);
                if (current >= 0)
                    PeerRows.Move(current, i);
                else
                    PeerRows.Insert(i, rows[i]);
            }
            RestoreSelectedRow();
        }
        finally
        {
            _syncingRows = false;
        }
        OnPropertyChanged(nameof(ShowSearching));
    }

    private void Sort(ObservableCollection<PeerViewModel> peers)
    {
        if (peers.Count < 2)
            return;

        Comparison<PeerViewModel> compare = PeerSort switch
        {
            "Host" => (a, b) => string.Compare(a.HostName, b.HostName, StringComparison.CurrentCultureIgnoreCase),
            "OS" => (a, b) => string.Compare(a.Os, b.Os, StringComparison.CurrentCultureIgnoreCase),
            "Unread" => (a, b) => a.Unread.CompareTo(b.Unread),
            _ => (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)
        };
        var ordered = peers.Order(Comparer<PeerViewModel>.Create(compare)).ToList();
        if (SortDescending)
            ordered.Reverse();
        for (var target = 0; target < ordered.Count; target++)
        {
            var current = peers.IndexOf(ordered[target]);
            if (current != target)
                peers.Move(current, target);
        }
    }
}

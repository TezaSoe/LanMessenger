using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LanMessenger.App.Services;
using LanMessenger.Core;
using Presence = LanMessenger.Core.Presence;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Transfers;
using Microsoft.Extensions.Logging;

namespace LanMessenger.App.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IChatService _chat;
    private PeerViewModel? _lastSelectedPeer;
    private readonly IFileLauncher _launcher;
    private readonly Dictionary<string, PeerViewModel> _peerIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, MessageViewModel> _messageIndex = new();
    private readonly Dictionary<Guid, TransferViewModel> _transferIndex = new();
    private readonly Microsoft.Extensions.Logging.ILogger? _logger;
    private readonly TimeProvider _clock;
    private readonly INicknameStore? _nicknames;

    /// <summary>Byte counts repaint the card at most this often while a transfer is downloading.</summary>
    private static readonly TimeSpan TransferPaintInterval = TimeSpan.FromMilliseconds(250);
    private readonly Dictionary<Guid, DateTimeOffset> _lastTransferPaint = [];
    private readonly Dictionary<Guid, TransferProgress> _deferredProgress = [];
    private bool _flushScheduled;

    /// <summary>Where clipboard images are saved; a removed chip's PNG is deleted from here.</summary>
    private readonly string _pastedFolder;

    public MainViewModel(IChatService chat, AppSettings settings, IFileLauncher? launcher = null,
        Microsoft.Extensions.Logging.ILogger? logger = null, TimeProvider? clock = null,
        INicknameStore? nicknames = null, string? dataFolder = null)
    {
        _chat = chat;
        _launcher = launcher ?? new PlatformFileLauncher();
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _nicknames = nicknames;
        _pastedFolder = PastedImageStore.ForDataFolder(dataFolder ?? AppInfo.DataFolder);
        Settings = settings;

        if (_nicknames is not null)
            _nicknames.Changed += OnNicknameChanged;

        _chat.PeerChanged += OnPeerChanged;
        _chat.MessageReceived += OnMessageReceived;
        _chat.MessageStateChanged += OnMessageStateChanged;
        _chat.FileOfferReceived += OnFileOfferReceived;
        _chat.TransferProgressChanged += OnTransferProgressChanged;
        _chat.SelfStatusChanged += (_, _) => OnUi(RefreshSelfStatus);
        NewMessages.OpenRequested += (_, nodeId) => OpenConversation(nodeId);

        // The timeline, not Messages: a message enters Messages first, while the timeline is still
        // empty, and a file never enters it.
        Timeline.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowEmptyConversation));
            OnPropertyChanged(nameof(ShowPickPeer));
        };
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

    /// <summary>The user's own presence, shown as a dot beside their name at the top left.</summary>
    public Presence.PresenceStatus SelfStatus => _chat.Self.Status;

    public string SelfStatusName => SelfStatus switch
    {
        Presence.PresenceStatus.Busy => "Busy",
        Presence.PresenceStatus.Idle => "Idle",
        _ => "Active"
    };

    public Avalonia.Media.IBrush SelfStatusBrush => PeerViewModel.BrushFor(SelfStatus);

    public string SelfStatusTip => $"Your status: {SelfStatusName}. Click to change it.";

    /// <summary>Recomputes the presence the mode resolves to and pushes it to the peers at once.</summary>
    public async Task SetSelfPresenceModeAsync(Presence.PresenceMode mode)
    {
        await _chat.SetPresenceModeAsync(mode).ConfigureAwait(true);
        OnUi(RefreshSelfStatus);
    }

    /// <summary>Raises the header dot properties after a status change from any source.</summary>
    public void RefreshSelfStatus()
    {
        OnPropertyChanged(nameof(SelfStatus));
        OnPropertyChanged(nameof(SelfStatusName));
        OnPropertyChanged(nameof(SelfStatusBrush));
        OnPropertyChanged(nameof(SelfStatusTip));
    }

    public IReadOnlyList<string> PeerSortOptions { get; } = ["Name", "Host", "OS", "Unread"];

    [ObservableProperty]
    private PeerViewModel? _selectedPeer;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _composeText = "";

    /// <summary>
    /// The one source of truth for who is receiving what is composed: the ticked peers, or — when none
    /// is ticked — the conversation currently open. Text, files and folders all send to this list, so
    /// the To: line can never disagree with what a send actually does.
    /// </summary>
    public IReadOnlyList<PeerViewModel> Recipients =>
        Peers.Where(p => p.IsSelected).ToList() is { Count: > 0 } ticked
            ? ticked
            : SelectedPeer is { } open
                ? [open]
                : [];

    private bool HasRecipients() => Recipients.Count > 0;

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

    /// <summary>The selected peer's presence name for the title dot's accessible name.</summary>
    public string ConversationStatusName => SelectedPeer?.StatusName ?? "Active";

    public Avalonia.Media.IBrush ConversationStatusBrush =>
        PeerViewModel.BrushFor(SelectedPeer?.Status ?? Presence.PresenceStatus.Active);
    public bool HasConversation => SelectedPeer is not null;
    public bool HasPeers => Peers.Count > 0;
    public bool HasNoPeers => Peers.Count == 0;
    public bool ShowEmptyConversation => HasConversation && Timeline.Count == 0;

    /// <summary>Not over the results of a search in all conversations, which needs no selected peer.</summary>
    public bool ShowPickPeer => !HasConversation && Timeline.Count == 0;

    /// <summary>The peers the next message or file will go to, shown as the To: line.</summary>
    /// <summary>
    /// Clipboard text for Copy and Copy all selected: one message copies its text, several copy one
    /// "name time: text" line each (transfers and separators are not messages, so they are skipped).
    /// </summary>
    public static string ClipboardText(IEnumerable<object> items)
    {
        var messages = items.OfType<MessageViewModel>().ToList();
        return messages.Count switch
        {
            0 => "",
            1 => messages[0].Text,
            _ => string.Join(Environment.NewLine,
                messages.Select(m => $"{m.Sender} {m.Time}: {m.Text}"))
        };
    }

    public string ToLine
    {
        get
        {
            var names = Recipients.Select(p => p.Name).ToList();
            return names.Count == 0 ? "To: (select a peer)" : "To: " + string.Join(", ", names);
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

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        var nodeIds = Recipients.Select(p => p.NodeId).ToList();
        if (nodeIds.Count == 0)
            return;

        var text = ComposeText;
        var chips = PendingAttachments.ToList();
        var hasText = !string.IsNullOrWhiteSpace(text);
        if (!hasText && chips.Count == 0)
            return;

        ComposeText = "";
        PendingAttachments.Clear();
        OnPropertyChanged(nameof(HasPendingAttachments));
        SendCommand.NotifyCanExecuteChanged();

        // One send time for the whole Send: the files keep it, the text sits one millisecond after
        // them, so the files come first in both timelines whatever order the network delivers them in.
        var sentUtc = DateTimeOffset.FromUnixTimeMilliseconds(_clock.GetUtcNow().ToUnixTimeMilliseconds());
        var textUtc = chips.Count > 0 ? sentUtc.AddMilliseconds(1) : sentUtc;

        // The offer hashes the files before it goes out; starting it first and sending the text
        // meanwhile means a large file never holds the text back.
        MissingSourceText = null;
        var offerTask = chips.Count > 0
            ? OfferFilesAsync(nodeIds, chips, sentUtc)
            : null;
        if (hasText)
        {
            var sent = await _chat.SendTextAsync(nodeIds, text, sentUtc: textUtc);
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

        if (offerTask is not null)
        {
            StatusText = $"Offering {chips.Count} item(s)…";
            try
            {
                var offers = await offerTask;
                StatusText = MissingSourceText ??
                             (offers.Count > 0 ? "File offer sent." : "File offer could not be sent.");
            }
            catch (Exception ex)
            {
                StatusText = $"File offer failed: {ex.Message}";
            }
        }
    }

    private async Task<IReadOnlyList<FileOfferDto>> OfferFilesAsync(
        List<string> nodeIds, List<AttachmentChip> chips, DateTimeOffset sentUtc)
    {
        var paths = chips.Select(c => c.Path).ToList();
        var missing = new List<string>();
        try
        {
            return await _chat.SendFilesAsync(nodeIds, paths, createdUtc: sentUtc, onMissingSource: missing.Add);
        }
        finally
        {
            if (missing.Count > 0)
                MissingSourceText = DescribeMissingSources(missing);
        }
    }

    /// <summary>The status line for files that were gone at Send; null when nothing was missing.</summary>
    public string? MissingSourceText { get; private set; }

    /// <summary>
    /// One sentence for the files that disappeared between attaching and Send, naming them, so the offer
    /// never goes out quietly without a file the user attached.
    /// </summary>
    public static string DescribeMissingSources(IReadOnlyList<string> missing) => missing.Count switch
    {
        0 => "",
        1 => $"{missing[0]} was moved or deleted before it was sent.",
        _ => $"{missing.Count} files were moved or deleted before they were sent: {string.Join(", ", missing)}."
    };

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
        var nodeIds = Recipients.Select(p => p.NodeId).ToList();
        if (nodeIds.Count == 0)
        {
            StatusText = "Select a peer before sending files.";
            return;
        }

        StatusText = $"Offering {paths.Count} item(s)…";
        MissingSourceText = null;
        var missing = new List<string>();
        await _chat.SendFilesAsync(nodeIds, paths, onMissingSource: missing.Add);
        if (missing.Count > 0)
            MissingSourceText = DescribeMissingSources(missing);
        StatusText = MissingSourceText ?? "File offer sent.";
    }

    // ---- Staged attachments (drafts) -------------------------------------------------------

    /// <summary>
    /// Files and folders picked for this conversation but not sent yet. They become chips in the
    /// compose box and go out only when Send is pressed, so a change of recipients applies to them.
    /// </summary>
    public ObservableCollection<AttachmentChip> PendingAttachments { get; } = [];

    public bool HasPendingAttachments => PendingAttachments.Count > 0;

    /// <summary>Per-conversation drafts: switching conversation parks the chips and restores them on return.</summary>
    private readonly Dictionary<string, List<AttachmentChip>> _drafts = [];

    /// <summary>Stages files and folders (a directory is kept whole; the service expands it on send).</summary>
    public void StagePaths(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (PendingAttachments.Any(c => string.Equals(c.Path, path, StringComparison.Ordinal)))
                continue;
            PendingAttachments.Add(new AttachmentChip(path, isFolder: Directory.Exists(path)));
        }
        OnPropertyChanged(nameof(HasPendingAttachments));
        SendCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Puts a clipboard image that was just saved as a PNG into the compose box. The PNG lives in the
    /// pasted folder and is deleted again when its chip is removed before sending.
    /// </summary>
    public void StagePastedImage(string pngPath) => StagePaths([pngPath]);

    /// <summary>Writes an encoded clipboard image as a PNG and shows it as a chip; failure keeps the box clear.</summary>
    public async Task AddPastedImageAsync(byte[] png, DateTimeOffset now, CancellationToken ct = default)
    {
        try
        {
            var path = await PastedImageStore.SaveAsync(_pastedFolder, png, now, ct);
            StagePastedImage(path);
        }
        catch (Exception ex)
        {
            StatusText = $"Could not save the pasted image: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RemoveAttachment(AttachmentChip chip)
    {
        PendingAttachments.Remove(chip);
        PastedImageStore.Delete(_pastedFolder, chip.Path);
        OnPropertyChanged(nameof(HasPendingAttachments));
        SendCommand.NotifyCanExecuteChanged();
    }

    private bool CanSend() =>
        (!string.IsNullOrWhiteSpace(ComposeText) || PendingAttachments.Count > 0) && HasRecipients();

    /// <summary>Saves the open conversation's chips when the selection moves away.</summary>
    private void ParkDraft(PeerViewModel? from)
    {
        if (from is null)
            return;
        if (PendingAttachments.Count == 0)
            _drafts.Remove(from.NodeId);
        else
            _drafts[from.NodeId] = PendingAttachments.ToList();
    }

    private void RestoreDraft(PeerViewModel? to)
    {
        PendingAttachments.Clear();
        if (to is not null && _drafts.Remove(to.NodeId, out var chips))
            foreach (var chip in chips)
                PendingAttachments.Add(chip);
        OnPropertyChanged(nameof(HasPendingAttachments));
        SendCommand.NotifyCanExecuteChanged();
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
            var added = new PeerViewModel(change.Peer, _nicknames?.GetNickname(change.Peer.NodeId));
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
        if (e.PropertyName == nameof(PeerViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(ToLine));
            SendCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName is nameof(PeerViewModel.Status) or nameof(PeerViewModel.StatusName)
                     or nameof(PeerViewModel.StatusBrush))
        {
            if (ReferenceEquals(sender, SelectedPeer))
            {
                OnPropertyChanged(nameof(ConversationStatusName));
                OnPropertyChanged(nameof(ConversationStatusBrush));
            }
        }
        else if (e.PropertyName == nameof(PeerViewModel.Unread) && PeerSort == "Unread")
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
            incoming: true, (offer.CreatedUtc ?? DateTimeOffset.UtcNow).ToLocalTime(), _launcher, _nicknames)
        {
            TotalBytes = offer.TotalBytes
        };
        _transferIndex[offer.TransferId] = transfer;
        Transfers.Insert(0, transfer);
        HasTransfers = true;
        _logger?.LogInformation(
            "Offer {TransferId} from {PeerNodeId} became a timeline item in {Conversation}; open={Open}.",
            offer.TransferId, offer.FromNodeId, offer.FromNodeId,
            SelectedPeer is { } selected && selected.NodeId == offer.FromNodeId);
        var isCurrent = SelectedPeer is { } peer && peer.NodeId == offer.FromNodeId;
        if (isCurrent)
            AddTransferToTimeline(transfer);

        // An offer is unread mail like a message: it badges the sender and joins the popup, unless
        // that conversation is already on screen in the focused window.
        if (!(isCurrent && IsWindowActive) && _peerIndex.TryGetValue(offer.FromNodeId, out var sender))
        {
            sender.Unread++;
            if (_chat.Settings.ShowMessagePopups)
                NewMessages.Show(sender.NodeId, sender.Name, DescribeOffer(offer), sender.Unread);
        }
        OnPropertyChanged(nameof(ToLine));
        StatusText = $"{DisplayName(offer.FromNodeId, offer.FromName)} offers “{offer.Title}”";
    });

    /// <summary>How an offer reads in the popup: a paperclip for files, a folder for a directory.</summary>
    private static string DescribeOffer(FileOfferDto offer) =>
        offer.Files.Any(f => f.RelativePath.Contains('/') || f.RelativePath.Contains('\\'))
            ? $"📁 {offer.Title}"
            : offer.Files.Count > 1
                ? $"📎 {offer.Files.Count} files"
                : $"📎 {offer.Title}";

    private void OnTransferProgressChanged(object? sender, TransferProgress progress) => OnUi(() =>
    {
        if (!_transferIndex.TryGetValue(progress.TransferId, out var transfer))
        {
            transfer = new TransferViewModel(_chat, progress.TransferId, progress.FileName, progress.PeerName,
                progress.PeerNodeId, progress.IsIncoming,
                (progress.CreatedUtc ?? DateTimeOffset.UtcNow).ToLocalTime(), _launcher, _nicknames)
            {
                TotalBytes = progress.TotalBytes
            };
            _transferIndex[progress.TransferId] = transfer;
            Transfers.Insert(0, transfer);
            HasTransfers = true;
            if (SelectedPeer is { } current && current.NodeId == transfer.PeerNodeId)
                AddTransferToTimeline(transfer);
        }

        // A copying download reports every chunk; repainting the card that often makes it crawl and
        // jitter. State changes always paint at once, byte counts at most four times a second.
        var now = DateTimeOffset.UtcNow;
        if (progress.State == transfer.State && progress.State == "downloading" &&
            _lastTransferPaint.TryGetValue(progress.TransferId, out var painted) &&
            now - painted < TransferPaintInterval)
        {
            _deferredProgress[progress.TransferId] = progress;
            ScheduleProgressFlush();
            return;
        }
        ApplyTransferProgress(transfer, progress);
    });

    private void ApplyTransferProgress(TransferViewModel transfer, TransferProgress progress)
    {
        // A cancel is final on either side: no later "cancelled", "failed", "accepted" or progress
        // update may overwrite the card. The core already drops late reports; this guards against
        // events that race the local cancel on the UI thread. Two exceptions, as in the core: the
        // sender pulling the offer back wins even over a receiver self-cancel, and a receiver who
        // cancelled their own download or whose download failed may resume it, which lifts the final
        // mark and moves our card back to "downloading".
        var isResume = transfer.State is "cancelledByReceiver" or "failed" && progress.State == "downloading";
        // "Expired", "No longer available", "Interrupted" and "Result unknown" are end states with no
        // action on the card: nothing a later event reports turns them back into a live transfer.
        if (TransferStates.IsClosed(transfer.State) && progress.State != transfer.State)
            return;
        if (!isResume &&
            progress.State != "cancelledBySender" &&
            transfer.State is "cancelled" or "cancelledBySender" or "cancelledByReceiver" &&
            progress.State is "offered" or "accepted" or "declined" or "downloading" or
                "cancelled" or "cancelledBySender" or "cancelledByReceiver")
            return;

        _lastTransferPaint[progress.TransferId] = DateTimeOffset.UtcNow;
        _deferredProgress.Remove(progress.TransferId);
        transfer.TotalBytes = progress.TotalBytes > 0 ? progress.TotalBytes : transfer.TotalBytes;
        transfer.BytesTransferred = progress.State == "completed"
            ? transfer.TotalBytes
            : Math.Clamp(progress.BytesTransferred, 0, Math.Max(transfer.TotalBytes, progress.BytesTransferred));
        if (progress.LocalPath is not null)
            transfer.SavedPath = progress.LocalPath;
        transfer.FileName = progress.FileName;
        transfer.Error = progress.Error;
        if (progress.State is "failed" or TransferStates.Undelivered && !string.IsNullOrEmpty(progress.Error))
            StatusText = progress.Error;
        if (progress.State is "offered" or "accepted" or "declined" or "downloading" or "completed" or "skipped" or "cancelled" or "cancelledBySender" or "cancelledByReceiver" or "failed"
            or TransferStates.Undelivered or TransferStates.Expired or TransferStates.Gone or TransferStates.Interrupted or TransferStates.Unknown)
            transfer.State = progress.State;
    }

    /// <summary>Copies a throttled progress sample onto the card soon after it was skipped.</summary>
    private void ScheduleProgressFlush()
    {
        if (_flushScheduled)
            return;
        _flushScheduled = true;
        _ = FlushProgressSoonAsync();
    }

    private async Task FlushProgressSoonAsync()
    {
        await Task.Delay(TransferPaintInterval).ConfigureAwait(false);
        OnUi(() =>
        {
            _flushScheduled = false;
            foreach (var (id, progress) in _deferredProgress.ToList())
            {
                if (_transferIndex.TryGetValue(id, out var transfer))
                    ApplyTransferProgress(transfer, progress);
                else
                    _deferredProgress.Remove(id);
            }
        });
    }

    partial void OnSelectedPeerChanged(PeerViewModel? value)
    {
        ParkDraft(_lastSelectedPeer);
        _lastSelectedPeer = value;
        RestoreDraft(value);
        OnPropertyChanged(nameof(ConversationTitle));
        OnPropertyChanged(nameof(ConversationStatusName));
        OnPropertyChanged(nameof(ConversationStatusBrush));
        OnPropertyChanged(nameof(HasConversation));
        OnPropertyChanged(nameof(ShowEmptyConversation));
        OnPropertyChanged(nameof(ShowPickPeer));
        OnPropertyChanged(nameof(ToLine));
        SendCommand.NotifyCanExecuteChanged();
        if (value is not null)
        {
            _ = LoadConversationAsync(value);
            return;
        }
        // The peer left or was deselected: its messages must not stay under "Select a peer".
        ClearTimeline();
    }

    private void ClearTimeline()
    {
        Messages.Clear();
        _messageIndex.Clear();
        Timeline.Clear();
        _oldestLoadedUnixMs = null;
    }

    /// <summary>Items loaded per page; older pages come in on scroll-up.</summary>
    public const int HistoryPageSize = 100;

    private long? _oldestLoadedUnixMs;

    /// <summary>UTC bounds of the active From/To filter; null means all history.</summary>
    private (DateTimeOffset FromUtc, DateTimeOffset ToUtcExclusive)? _activeRange;

    public bool HasActiveRange => _activeRange is not null;

    /// <summary>Local calendar day the filtered history starts at (empty: all history).</summary>
    [ObservableProperty]
    private DateTimeOffset? _rangeFrom;

    /// <summary>Local calendar day the filtered history ends at, inclusive (empty: all history).</summary>
    [ObservableProperty]
    private DateTimeOffset? _rangeTo;

    /// <summary>
    /// Rebuilds the timeline from disk for the chosen From/To days. Either side empty means all
    /// history; the range also bounds paging, search and export.
    /// </summary>
    [RelayCommand]
    public async Task ApplyRangeAsync()
    {
        if (SelectedPeer is not { } peer)
            return;

        if (RangeFrom is not { } from || RangeTo is not { } to)
        {
            _activeRange = null;
        }
        else
        {
            var start = new DateTimeOffset(from.LocalDateTime.Date);
            var endExclusive = new DateTimeOffset(to.LocalDateTime.Date.AddDays(1));
            if (endExclusive <= start)
            {
                StatusText = "The To date is before the From date.";
                return;
            }
            _activeRange = (start.ToUniversalTime(), endExclusive.ToUniversalTime());
        }

        OnPropertyChanged(nameof(HasActiveRange));
        await LoadConversationAsync(peer);
    }

    [RelayCommand]
    private async Task ClearRangeAsync()
    {
        RangeFrom = null;
        RangeTo = null;
        if (SelectedPeer is { } peer)
        {
            _activeRange = null;
            OnPropertyChanged(nameof(HasActiveRange));
            await LoadConversationAsync(peer);
        }
    }

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private bool _searchAllConversations;

    public bool HasSearch => !string.IsNullOrWhiteSpace(SearchText);

    partial void OnSearchTextChanged(string value) => OnPropertyChanged(nameof(HasSearch));

    private async Task LoadConversationAsync(PeerViewModel peer)
    {
        var range = _activeRange;
        var page = range is { } bounds
            ? await _chat.GetConversationRangeAsync(peer.NodeId, bounds.FromUtc, bounds.ToUtcExclusive.AddTicks(-1))
            : await _chat.GetConversationPageAsync(peer.NodeId, DateTimeOffset.MaxValue, HistoryPageSize);
        var transfers = range is { } span
            ? await _chat.GetTransferRangeAsync(peer.NodeId, span.FromUtc, span.ToUtcExclusive)
            : await _chat.GetTransfersAsync(peer.NodeId);
        OnUi(() =>
        {
            // Another peer, or none, was selected while this one was loading.
            if (SelectedPeer?.NodeId != peer.NodeId)
                return;
            Messages.Clear();
            _messageIndex.Clear();
            Timeline.Clear();
            // A filtered view is complete in one load: no paging past its first day.
            _oldestLoadedUnixMs = range is null && page.Count > 0 ? page[0].TimestampUtc.ToUnixTimeMilliseconds() : null;
            foreach (var message in page)
                AddOrUpdateMessage(message);
            foreach (var record in transfers)
            {
                if (_transferIndex.TryGetValue(record.Id, out var live))
                {
                    AddTransferToTimeline(live);
                    continue;
                }
                var card = new TransferViewModel(_chat, record.Id, record.Title, record.PeerName,
                    record.PeerNodeId, record.IsIncoming,
                    DateTimeOffset.FromUnixTimeMilliseconds(record.TimestampUnixMs).ToLocalTime(), _launcher,
                    _nicknames)
                {
                    TotalBytes = record.TotalBytes,
                    BytesTransferred = record.BytesTransferred,
                    // A row the transfer service still holds (a live offer, or one restored from the
                    // database at startup) shows its real saved state and keeps its buttons. Only a
                    // row from an earlier session with no live offer behind it is mapped in one place
                    // to what really happened, with no action button.
                    State = _chat.IsTransferHeld(record.Id)
                        ? record.State
                        : TransferStates.AfterRestart(record.State, record.IsIncoming),
                    Error = record.Error,
                    SavedPath = record.SavedPath
                };
                // A rebuilt card is the live card: later progress updates this one, not a duplicate.
                _transferIndex[record.Id] = card;
                AddTransferToTimeline(card);
            }
            OnPropertyChanged(nameof(ShowEmptyConversation));
            // Reading happens only when the conversation is on screen and the window is focused:
            // the receipt goes out now, or when the window is activated with this peer still selected.
            MarkConversationRead();
        });
    }

    /// <summary>Adds the next older page above the current timeline; scroll position is kept by the view.</summary>
    public async Task<bool> LoadOlderAsync()
    {
        if (SelectedPeer is not { } peer || _oldestLoadedUnixMs is not { } before)
            return false;

        if (_activeRange is { } bounds && before <= bounds.FromUtc.ToUnixTimeMilliseconds())
            return false;

        var page = await _chat.GetConversationPageAsync(peer.NodeId,
            DateTimeOffset.FromUnixTimeMilliseconds(before), HistoryPageSize);
        if (_activeRange is { } range)
            page = page.Where(m => m.TimestampUtc >= range.FromUtc && m.TimestampUtc < range.ToUtcExclusive).ToList();
        if (page.Count == 0)
            return false;

        OnUi(() =>
        {
            foreach (var message in page)
                AddOrUpdateMessage(message);
            _oldestLoadedUnixMs = page[0].TimestampUtc.ToUnixTimeMilliseconds();
        });
        return true;
    }

    public bool CanLoadOlder => SelectedPeer is not null && _oldestLoadedUnixMs is not null;

    /// <summary>Searches the open conversation (or all of them) and shows the hits with date separators.</summary>
    [RelayCommand]
    private async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchText))
            return;

        var peerNodeId = SearchAllConversations ? null : SelectedPeer?.NodeId;
        var hits = await _chat.SearchMessagesAsync(SearchText.Trim(), peerNodeId, 200);
        if (_activeRange is { } range)
            hits = hits.Where(m => m.TimestampUtc >= range.FromUtc && m.TimestampUtc < range.ToUtcExclusive).ToList();
        OnUi(() =>
        {
            Messages.Clear();
            _messageIndex.Clear();
            Timeline.Clear();
            _oldestLoadedUnixMs = null;
            foreach (var hit in hits)
                AddOrUpdateMessage(hit);
            StatusText = hits.Count == 0 ? "No matches." : $"{hits.Count} match(es).";
            OnPropertyChanged(nameof(ShowEmptyConversation));
        });
    }

    /// <summary>Leaves search results and reloads the open conversation.</summary>
    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = "";
        StatusText = "";
        if (SelectedPeer is { } peer)
            _ = LoadConversationAsync(peer);
        else
            ClearTimeline();
    }

    /// <summary>Plain-text or CSV export of one conversation over a date range (local dates, inclusive).</summary>
    public async Task<string> BuildExportAsync(DateTimeOffset from, DateTimeOffset to, bool csv)
    {
        if (SelectedPeer is not { } peer)
            return "";

        var start = new DateTimeOffset(from.Date, from.Offset);
        var end = new DateTimeOffset(to.Date.AddDays(1).AddTicks(-1), to.Offset);
        var messages = await _chat.GetConversationRangeAsync(peer.NodeId, start, end);

        var builder = new System.Text.StringBuilder();
        if (csv)
        {
            builder.AppendLine("timestamp,from,text");
            foreach (var message in messages)
            {
                var local = message.TimestampUtc.ToLocalTime();
                var sender = message.IsIncoming ? message.PeerName : "You";
                builder.Append(local.ToString("yyyy-MM-dd HH:mm:ss")).Append(',')
                    .Append(Csv(sender)).Append(',')
                    .Append(Csv(message.Text)).AppendLine();
            }
        }
        else
        {
            foreach (var message in messages)
            {
                var local = message.TimestampUtc.ToLocalTime();
                var sender = message.IsIncoming ? message.PeerName : "You";
                builder.Append(local.ToString("yyyy-MM-dd HH:mm")).Append("  ")
                    .Append(sender).Append(": ").AppendLine(message.Text);
            }
        }
        return builder.ToString();

        static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
    }

    /// <summary>Today / Yesterday / yyyy-MM-dd for a local date.</summary>
    public static string DateLabel(DateTime date)
    {
        if (date.Date == DateTime.Today)
            return "Today";
        if (date.Date == DateTime.Today.AddDays(-1))
            return "Yesterday";
        return date.ToString("yyyy-MM-dd");
    }

    private void AddOrUpdateMessage(ChatMessage message)
    {
        if (_messageIndex.TryGetValue(message.Id, out var existing))
        {
            existing.State = message.State;
            return;
        }

        var vm = new MessageViewModel(message, _chat, _nicknames);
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

        // Date separators ("Today", "Yesterday", yyyy-MM-dd) sit above the first item of each day.
        var date = itemTime.Date;
        var previousDate = index > 0
            ? Timeline[index - 1] switch
            {
                MessageViewModel m => m.LocalDate,
                TransferViewModel t => t.Timestamp.Date,
                DateSeparatorViewModel s => s.Date,
                _ => (DateTime?)null
            }
            : null;
        if (previousDate != date)
            Timeline.Insert(index, new DateSeparatorViewModel(date));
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
            var vm = new PeerViewModel(peer, _nicknames?.GetNickname(peer.NodeId));
            vm.PropertyChanged += OnPeerPropertyChanged;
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

    /// <summary>The local nickname when there is one, otherwise the name the peer sent.</summary>
    public string DisplayName(string nodeId, string realName) => _nicknames?.GetNickname(nodeId) ?? realName;

    /// <summary>
    /// Sets or clears a local nickname. It is stored on this computer only and refreshed in every
    /// open view through <see cref="OnNicknameChanged"/>. A save that fails is reported in the status
    /// text: the name stays usable for this session and the app does not crash.
    /// </summary>
    public async Task SetNicknameAsync(string nodeId, string? nickname)
    {
        if (_nicknames is null)
            return;
        try
        {
            await _nicknames.SetNicknameAsync(nodeId, nickname);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = $"Could not save the nickname: {ex.Message}";
        }
    }

    private void OnNicknameChanged(object? sender, string nodeId) => OnUi(() =>
    {
        // Every card showing this peer is refreshed, including transfer cards loaded from history:
        // those are not in the Transfers collection, so a rename would otherwise leave them stale.
        foreach (var message in Messages.Where(m => m.PeerNodeId == nodeId))
            message.RefreshSender();
        foreach (var transfer in Timeline.OfType<TransferViewModel>().Where(t => t.PeerNodeId == nodeId))
            transfer.RefreshSender();

        if (!_peerIndex.TryGetValue(nodeId, out var peer))
            return;

        peer.Nickname = _nicknames?.GetNickname(nodeId);
        ApplyPeerSort();
        if (SelectedPeer?.NodeId == nodeId)
            OnPropertyChanged(nameof(ConversationTitle));
        if (Recipients.Any(p => p.NodeId == nodeId))
            OnPropertyChanged(nameof(ToLine));

        foreach (var transfer in Transfers.Where(t => t.PeerNodeId == nodeId))
            transfer.RefreshSender();
        NewMessages.Rename(nodeId, peer.Name);
    });

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    /// <summary>Stops pending coalesced repaints.</summary>
    public void Dispose()
    {
        _flushScheduled = false;
        _deferredProgress.Clear();
        if (_nicknames is not null)
            _nicknames.Changed -= OnNicknameChanged;
    }
}

/// <summary>A "Today" / "Yesterday" / yyyy-MM-dd row in the timeline.</summary>
public sealed class DateSeparatorViewModel
{
    public DateSeparatorViewModel(DateTime date)
    {
        Date = date.Date;
        Label = MainViewModel.DateLabel(Date);
    }

    public DateTime Date { get; }
    public string Label { get; }
}

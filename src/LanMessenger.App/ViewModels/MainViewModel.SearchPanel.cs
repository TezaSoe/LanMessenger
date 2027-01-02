using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LanMessenger.Core.Models;
using Microsoft.Extensions.Logging;

namespace LanMessenger.App.ViewModels;

/// <summary>The search row and the From/To row under the conversation title, which can be folded away.</summary>
public partial class MainViewModel
{
    /// <summary>One state for all peers; it is saved, so the app starts the way it was left.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchPanelTip), nameof(ShowFilterMark))]
    private bool _isSearchPanelOpen;

    /// <summary>What a conversation is limited to. A message must pass both, the text and the days.</summary>
    /// <param name="Search">The searched text; null means none. Text that is only typed does not count.</param>
    /// <param name="From">First local day; null leaves the past open.</param>
    /// <param name="To">Last local day, inclusive; null leaves the future open.</param>
    private sealed record TimelineFilter(string? Search, DateTimeOffset? From, DateTimeOffset? To)
    {
        public static readonly TimelineFilter None = new(null, null, null);

        /// <summary>UTC bounds of the days; null means all history. Computed: "with" would copy a stored one.</summary>
        public (DateTimeOffset FromUtc, DateTimeOffset ToUtcExclusive)? Range => From is null && To is null
            ? null
            : (From is { } from
                    ? new DateTimeOffset(from.LocalDateTime.Date).ToUniversalTime()
                    : DateTimeOffset.MinValue,
                To is { } to
                    ? new DateTimeOffset(to.LocalDateTime.Date.AddDays(1)).ToUniversalTime()
                    : DateTimeOffset.MaxValue);

        public bool Contains(DateTimeOffset time) =>
            Range is not { } range || time >= range.FromUtc && time < range.ToUtcExclusive;

        /// <param name="text">The text of a message; null for a file, which no search finds.</param>
        /// <param name="time">When it was sent.</param>
        public bool Shows(string? text, DateTimeOffset time) => Contains(time) &&
            (Search is null || text is not null && text.Contains(Search, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The filter of each conversation, by node id; one without a filter is not in it.</summary>
    private readonly Dictionary<string, TimelineFilter> _peerFilters = [];

    /// <summary>
    /// The filter for every conversation, set while "for all users' conversations" is ticked; it replaces the ones above.
    /// Without a selected peer it holds what was asked for until a peer is chosen.
    /// </summary>
    private TimelineFilter? _sharedFilter;

    /// <summary>The filter of what is on screen.</summary>
    private TimelineFilter _filter = TimelineFilter.None;

    /// <summary>The timeline shows the hits of all conversations, not those of the selected one.</summary>
    private bool _showsAllHits;

    /// <summary>
    /// Per conversation, the messages and files that came or went while its filter hid them. They are kept
    /// until a filter shows them, so the notice is there again after a visit to another conversation.
    /// </summary>
    private readonly Dictionary<string, Dictionary<Guid, (string? Text, DateTimeOffset Time)>> _hiddenItems = [];

    /// <summary>Counts the loads of the timeline, so that a slow one never replaces a newer one.</summary>
    private int _timelineLoad;

    /// <summary>Why the chosen dates cannot be used; empty when they can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRangeError))]
    private string _rangeError = "";

    public bool HasRangeError => RangeError.Length > 0;

    /// <summary>RangeFrom and RangeTo were set here, not by the user; the date pickers of the window follow.</summary>
    public event EventHandler? RangeShown;

    /// <summary>New messages and files of the open conversation that its filter kept off the screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenNew), nameof(HiddenNewText))]
    private int _hiddenNew;

    public bool HasHiddenNew => HiddenNew > 0;

    public string HiddenNewText => HiddenNew == 1
        ? "1 new message is hidden by the filter."
        : $"{HiddenNew} new messages are hidden by the filter.";

    public bool HasActiveSearch => _filter.Search is not null;

    /// <summary>A search, or dates that end before now: a new message may be missing in the timeline.</summary>
    private bool FilterHidesNewMessages =>
        HasActiveSearch || !_filter.Contains(DateTimeOffset.UtcNow);

    public string EmptyConversationText => HasActiveSearch || HasActiveRange
        ? "No messages match the filter."
        : "No messages yet. Say hello.";

    public string SearchPanelTip => IsSearchPanelOpen ? "Hide search and dates" : "Show search and dates";

    /// <summary>With the panel folded nothing else would say why messages are missing.</summary>
    public bool ShowFilterMark => !IsSearchPanelOpen && FilterMark.Length > 0;

    public string FilterMark => (HasActiveSearch, HasActiveRange) switch
    {
        (true, true) => "Search and date filter active",
        (true, false) => "Search active",
        (false, true) => "Date filter active",
        _ => ""
    };

    [RelayCommand]
    private void ToggleSearchPanel()
    {
        IsSearchPanelOpen = !IsSearchPanelOpen;
        _ = SaveSearchPanelAsync(IsSearchPanelOpen);
    }

    private async Task SaveSearchPanelAsync(bool open)
    {
        // The live settings: Save in the Settings window replaces the object given at startup.
        var settings = _chat.Settings;
        settings.ShowSearchPanel = open;
        try
        {
            await _chat.SaveSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            // The panel itself works; only the next start does not know about it.
            _logger?.LogWarning(ex, "Could not save the state of the search panel");
        }
    }

    /// <summary>Searches the open conversation (or all of them) within the dates, if some are chosen.</summary>
    [RelayCommand]
    private async Task SearchAsync()
    {
        if (!HasSearch)
        {
            // Searching for nothing shows everything again.
            await ClearSearchAsync();
            return;
        }

        SetFilter(_filter with { Search = SearchText.Trim() });
        _showsAllHits = _sharedFilter is not null;
        await ReloadTimelineAsync();
    }

    /// <summary>Ends the search; the dates stay.</summary>
    [RelayCommand]
    private async Task ClearSearchAsync()
    {
        StatusText = "";
        SearchText = "";
        SetFilter(_filter with { Search = null });
        await ReloadTimelineAsync();
    }

    /// <summary>Ends the search and the dates, so that the newest messages are visible.</summary>
    [RelayCommand]
    private async Task ShowAllAsync()
    {
        StatusText = "";
        SetFilter(TimelineFilter.None);
        ShowFilterInputs();
        await ReloadTimelineAsync();
    }

    /// <summary>Sets the filter of the selected conversation or, with "for all users' conversations" ticked, of every one.</summary>
    private void SetFilter(TimelineFilter filter)
    {
        var none = filter == TimelineFilter.None;
        if (SearchAllConversations || SelectedPeer is null)
        {
            _peerFilters.Clear();
            _sharedFilter = none ? null : filter;
        }
        else
        {
            _sharedFilter = null;
            if (none)
                _peerFilters.Remove(SelectedPeer.NodeId);
            else
                _peerFilters[SelectedPeer.NodeId] = filter;
        }
        if (filter.Search is null)
            _showsAllHits = false;
        _filter = filter;
        NotifyFilters();
    }

    /// <summary>Another peer was selected: its own filter applies, or the one for all.</summary>
    private void ShowFilterOf(PeerViewModel? peer)
    {
        if (peer is not null)
        {
            _showsAllHits = false;
            // Asked for before a peer was chosen, without the tick: it belongs to this one.
            if (!SearchAllConversations && _sharedFilter is { } asked)
            {
                _peerFilters[peer.NodeId] = asked;
                _sharedFilter = null;
            }
        }
        _filter = peer is null ? _sharedFilter ?? TimelineFilter.None : FilterOf(peer.NodeId);
        ShowFilterInputs();
        NotifyFilters();
    }

    private TimelineFilter FilterOf(string nodeId) =>
        _sharedFilter ?? _peerFilters.GetValueOrDefault(nodeId) ?? TimelineFilter.None;

    /// <summary>Without the tick a filter for all goes on in the selected conversation only.</summary>
    partial void OnSearchAllConversationsChanged(bool value)
    {
        if (value || _sharedFilter is null || SelectedPeer is not { } peer)
            return;
        ShowFilterOf(peer);
        _ = ReloadTimelineAsync();
    }

    /// <summary>The search box and the dates show the filter that is on.</summary>
    private void ShowFilterInputs()
    {
        SearchText = _filter.Search ?? "";
        RangeFrom = _filter.From;
        RangeTo = _filter.To;
        RangeError = "";
        RangeShown?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A message was sent or received: it joins the timeline, or is noted when its filter hides it.</summary>
    private void AddLiveMessage(ChatMessage message)
    {
        var isCurrent = SelectedPeer?.NodeId == message.PeerNodeId;
        if (isCurrent && _messageIndex.ContainsKey(message.Id) ||
            !NoteIfHidden(message.PeerNodeId, message.Id, message.Text, message.TimestampUtc) && isCurrent)
            AddOrUpdateMessage(message);
    }

    /// <summary>The same for a file. A search looks at messages only, so it hides every file.</summary>
    private void AddLiveTransfer(TransferViewModel transfer)
    {
        if (!NoteIfHidden(transfer.PeerNodeId, transfer.TransferId, null, transfer.Timestamp) &&
            SelectedPeer?.NodeId == transfer.PeerNodeId)
            AddTransferToTimeline(transfer);
    }

    private bool NoteIfHidden(string nodeId, Guid id, string? text, DateTimeOffset time)
    {
        if (FilterOf(nodeId).Shows(text, time))
            return false;
        if (!_hiddenItems.TryGetValue(nodeId, out var items))
            _hiddenItems[nodeId] = items = [];
        items[id] = (text, time);
        CountHiddenNew();
        return true;
    }

    /// <summary>Updates the notice of the selected conversation and forgets what its filter shows now.</summary>
    private void CountHiddenNew()
    {
        if (SelectedPeer is not { } peer || !_hiddenItems.TryGetValue(peer.NodeId, out var items))
        {
            HiddenNew = 0;
            return;
        }
        foreach (var (id, item) in items.ToList())
            if (_filter.Shows(item.Text, item.Time))
                items.Remove(id);
        if (items.Count == 0)
            _hiddenItems.Remove(peer.NodeId);
        HiddenNew = items.Count;
    }

    /// <summary>The one way to fill the timeline: the selected peer with every filter that is on.</summary>
    private async Task ReloadTimelineAsync()
    {
        var load = ++_timelineLoad;
        CountHiddenNew();
        if (_filter.Search is { } text && (_showsAllHits || SelectedPeer is not null))
            await LoadSearchHitsAsync(text, _showsAllHits ? null : SelectedPeer?.NodeId, load);
        else if (SelectedPeer is { } peer)
            await LoadConversationAsync(peer, load);
        else
            ClearTimeline();
    }

    private async Task LoadSearchHitsAsync(string text, string? peerNodeId, int load)
    {
        // The limit counts from the newest hit, so with dates it would drop hits inside them.
        var range = _filter.Range;
        var hits = await _chat.SearchMessagesAsync(text, peerNodeId, range is null ? 200 : int.MaxValue);
        if (range is { } bounds)
            hits = hits.Where(m => m.TimestampUtc >= bounds.FromUtc && m.TimestampUtc < bounds.ToUtcExclusive).ToList();
        OnUi(() =>
        {
            if (load != _timelineLoad)
                return;
            ClearTimeline();
            foreach (var hit in hits)
                AddOrUpdateMessage(hit);
            StatusText = hits.Count == 0 ? "No matches." : $"{hits.Count} match(es).";
            OnPropertyChanged(nameof(ShowEmptyConversation));
        });
    }

    private void NotifyFilters()
    {
        OnPropertyChanged(nameof(HasActiveSearch));
        OnPropertyChanged(nameof(EmptyConversationText));
        OnPropertyChanged(nameof(HasActiveRange));
        OnPropertyChanged(nameof(FilterMark));
        OnPropertyChanged(nameof(ShowFilterMark));
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace LanMessenger.App.ViewModels;

/// <summary>The search row and the From/To row under the conversation title, which can be folded away.</summary>
public partial class MainViewModel
{
    /// <summary>One state for all peers; it is saved, so the app starts the way it was left.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchPanelGlyph), nameof(SearchPanelTip), nameof(ShowFilterMark))]
    private bool _isSearchPanelOpen;

    /// <summary>
    /// The text of the search that is on; null means none. Text that is only typed does not count.
    /// Like the dates it stays on for every conversation until it is cleared, and a message must pass both.
    /// </summary>
    private string? _activeSearch;

    /// <summary>The search that is on covers all conversations.</summary>
    private bool _searchedAll;

    /// <summary>Counts the loads of the timeline, so that a slow one never replaces a newer one.</summary>
    private int _timelineLoad;

    /// <summary>Why the chosen dates cannot be used; empty when they can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRangeError))]
    private string _rangeError = "";

    public bool HasRangeError => RangeError.Length > 0;

    /// <summary>The dates were cleared; the date pickers of the window follow.</summary>
    public event EventHandler? RangeCleared;

    public bool HasActiveSearch => _activeSearch is not null;

    /// <summary>A search, or dates that end before now: a new message may be missing in the timeline.</summary>
    private bool FilterHidesNewMessages =>
        HasActiveSearch || _activeRange is { } range &&
        (range.ToUtcExclusive <= DateTimeOffset.UtcNow || range.FromUtc > DateTimeOffset.UtcNow);

    public string EmptyConversationText => HasActiveSearch || HasActiveRange
        ? "No messages match the filter."
        : "No messages yet. Say hello.";

    public string SearchPanelGlyph => IsSearchPanelOpen ? "▾" : "▸";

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

        _activeSearch = SearchText.Trim();
        _searchedAll = SearchAllConversations || SelectedPeer is null;
        NotifyFilters();
        await ReloadTimelineAsync();
    }

    /// <summary>Ends the search; the dates stay.</summary>
    [RelayCommand]
    private async Task ClearSearchAsync()
    {
        ResetSearch();
        await ReloadTimelineAsync();
    }

    private void ResetSearch()
    {
        SearchText = "";
        StatusText = "";
        _activeSearch = null;
        _searchedAll = false;
        NotifyFilters();
    }

    private void ResetRange()
    {
        RangeFrom = null;
        RangeTo = null;
        RangeError = "";
        _activeRange = null;
        NotifyFilters();
        RangeCleared?.Invoke(this, EventArgs.Empty);
    }

    private void ResetFilters()
    {
        ResetSearch();
        ResetRange();
    }

    /// <summary>The one way to fill the timeline: the selected peer with every filter that is on.</summary>
    private async Task ReloadTimelineAsync()
    {
        var load = ++_timelineLoad;
        if (_activeSearch is { } text && (_searchedAll || SelectedPeer is not null))
            await LoadSearchHitsAsync(text, _searchedAll ? null : SelectedPeer?.NodeId, load);
        else if (SelectedPeer is { } peer)
            await LoadConversationAsync(peer, load);
        else
            ClearTimeline();
    }

    private async Task LoadSearchHitsAsync(string text, string? peerNodeId, int load)
    {
        // The limit counts from the newest hit, so with dates it would drop hits inside them.
        var range = _activeRange;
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

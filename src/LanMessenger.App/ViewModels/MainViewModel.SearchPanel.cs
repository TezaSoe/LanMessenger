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
    /// True while the timeline holds search hits. Text in the search box alone does not count:
    /// opening another conversation shows all of it, with the text still in the box.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterMark), nameof(ShowFilterMark))]
    private bool _showsSearchResults;

    public string SearchPanelGlyph => IsSearchPanelOpen ? "▾" : "▸";

    public string SearchPanelTip => IsSearchPanelOpen ? "Hide search and dates" : "Show search and dates";

    /// <summary>With the panel folded nothing else would say why messages are missing.</summary>
    public bool ShowFilterMark => !IsSearchPanelOpen && FilterMark.Length > 0;

    public string FilterMark => (ShowsSearchResults, HasActiveRange) switch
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

    private void NotifyActiveRange()
    {
        OnPropertyChanged(nameof(HasActiveRange));
        OnPropertyChanged(nameof(FilterMark));
        OnPropertyChanged(nameof(ShowFilterMark));
    }
}

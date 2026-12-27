using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LanMessenger.App.ViewModels;

/// <summary>The caption above the peers that are not on the LAN now.</summary>
public sealed class OfflineHeaderViewModel
{
    public string Text => "OFFLINE";
}

/// <summary>"Hidden (2) ▸" below the offline peers: opens and closes the list of removed peers.</summary>
public sealed partial class HiddenHeaderViewModel(Action toggled) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    private int _count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    private bool _isExpanded;

    public string Text => $"Hidden ({Count}) {(IsExpanded ? "▾" : "▸")}";

    [RelayCommand]
    private void Toggle()
    {
        IsExpanded = !IsExpanded;
        toggled();
    }
}

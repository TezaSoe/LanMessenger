using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LanMessenger.App.ViewModels;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Startup;

namespace LanMessenger.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(IChatService chat, AppSettings settings, IStartupRegistrar? startup = null)
    {
        InitializeComponent();
        _viewModel = new SettingsViewModel(chat, settings, startup);
        DataContext = _viewModel;
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (await _viewModel.SaveAsync())
        {
            App.ApplyTheme(_viewModel.Theme);
            if (!_viewModel.PortsChanged)
                Close();
        }
        else
        {
            // Everything that can be refused is on this tab.
            SettingsTabs.SelectedItem = GeneralTab;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose the download folder",
            AllowMultiple = false
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            _viewModel.DownloadDirectory = path;
    }
}

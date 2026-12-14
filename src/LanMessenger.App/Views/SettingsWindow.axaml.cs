using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LanMessenger.App.ViewModels;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;

namespace LanMessenger.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(IChatService chat, AppSettings settings)
    {
        InitializeComponent();
        _viewModel = new SettingsViewModel(chat, settings);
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

using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Messenger.App.ViewModels;

namespace Messenger.App.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
    }

    public void AttachViewModel(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        viewModel.Messages.CollectionChanged += OnMessagesChanged;
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && MessageList.ItemCount > 0)
            MessageList.ScrollIntoView(MessageList.ItemCount - 1);
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        var window = new SettingsWindow(_viewModel.Chat, _viewModel.Settings);
        window.ShowDialog(this);
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) =>
        (Avalonia.Application.Current as App)?.ExitApplication();

    private void OnAboutClick(object? sender, RoutedEventArgs e) =>
        new AboutWindow().ShowDialog(this);

    /// <summary>Asks the user how to resolve a name that already exists on disk.</summary>
    public async Task<Messenger.Core.Transfers.NameConflictDecision> AskNameConflictAsync(
        Messenger.Core.Transfers.NameConflictRequest request)
    {
        var dialog = new NameConflictWindow(request);
        var decision = await dialog.ShowDialog<Messenger.Core.Transfers.NameConflictDecision?>(this);
        return decision ?? new Messenger.Core.Transfers.NameConflictDecision(
            Messenger.Core.Transfers.NameConflictAction.Skip);
    }

    private void OnThemeSystem(object? sender, RoutedEventArgs e) => App.ApplyTheme("System");
    private void OnThemeLight(object? sender, RoutedEventArgs e) => App.ApplyTheme("Light");
    private void OnThemeDark(object? sender, RoutedEventArgs e) => App.ApplyTheme("Dark");

    private async void OnAttachFilesClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose files to send",
            AllowMultiple = true
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Cast<string>().ToList();
        await _viewModel.SendFilesAsync(paths);
    }

    private async void OnAttachFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a folder to send",
            AllowMultiple = false
        });
        var paths = folders.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Cast<string>().ToList();
        await _viewModel.SendFilesAsync(paths);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer?.TryGetFiles() is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_viewModel is null)
            return;
        var paths = e.DataTransfer?.TryGetFiles()?
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrEmpty(p))
            .Cast<string>()
            .ToList() ?? [];
        e.Handled = true;
        await _viewModel.SendFilesAsync(paths);
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_viewModel is null)
            return;
        if (Avalonia.Application.Current is App { TrayAvailable: true } &&
            _viewModel.Chat.Settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
        }
    }

    public void ShowStartupError(Exception exception, int? port = null)
    {
        Title = "LAN Messenger — start failed";
        Content = new ScrollViewer
        {
            Padding = new Avalonia.Thickness(20),
            Content = new TextBlock
            {
                Text = Messenger.Core.Instance.StartupError.Describe(exception, port) +
                       "\n\nCheck the log in the app data folder (logs/messenger-*.log).",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            }
        };
    }
}

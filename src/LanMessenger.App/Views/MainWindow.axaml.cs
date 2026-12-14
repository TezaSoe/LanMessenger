using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LanMessenger.App.ViewModels;

namespace LanMessenger.App.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;
    private ScrollViewer? _scroll;
    private bool _openConversationAtTheEnd;
    private bool _followingBottom = true;

    public MainWindow()
    {
        InitializeComponent();
        Activated += (_, _) => _viewModel?.SetWindowActive(true);
        Deactivated += (_, _) => _viewModel?.SetWindowActive(false);
    }

    public void AttachViewModel(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        viewModel.Timeline.CollectionChanged += OnTimelineChanged;
    }

    /// <summary>
    /// New items follow the conversation only when it is already at the bottom; a reader who scrolled
    /// up keeps their place and gets the "New messages" button instead.
    /// </summary>
    private void OnTimelineChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        HookScroll();
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            // A different conversation was loaded: always start at the newest item.
            _openConversationAtTheEnd = true;
            _followingBottom = true;
            ShowNewMessages(false);
            return;
        }

        if (e.Action != NotifyCollectionChangedAction.Add || MessageList.ItemCount == 0)
            return;

        HookScroll();
        if (_openConversationAtTheEnd || AtBottom())
            ScrollToEnd();
        else
            ShowNewMessages(true);
    }

    private void HookScroll()
    {
        if (_scroll is not null)
            return;
        _scroll = MessageList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_scroll is not null)
            _scroll.ScrollChanged += OnScrollChanged;
    }

    /// <summary>
    /// A timeline item can grow or shrink without a new item being added: accepting a transfer swaps
    /// buttons for a progress bar, a thumbnail arrives, a state label wraps. If the reader was at the
    /// bottom, keep the view pinned there instead of letting the newest content slide out of sight.
    /// </summary>
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scroll is null)
            return;

        if (e.OffsetDelta.Y < 0 && e.ExtentDelta.Y >= 0)
            _followingBottom = AtBottom();

        if (e.ExtentDelta.Y != 0 && _followingBottom)
        {
            PinToBottom();
            return;
        }

        if (e.OffsetDelta.Y != 0 || e.ViewportDelta.Y != 0)
            _followingBottom = AtBottom();
        if (_followingBottom)
            ShowNewMessages(false);
    }

    private void PinToBottom()
    {
        if (_scroll is null)
            return;
        var maxOffset = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        if (Math.Abs(_scroll.Offset.Y - maxOffset) > 0.5)
            _scroll.Offset = new Avalonia.Vector(_scroll.Offset.X, maxOffset);
        ShowNewMessages(false);
    }

    private bool AtBottom() => _scroll is null ||
        TimelineScrollPolicy.ShouldFollow(_scroll.Offset.Y, _scroll.Extent.Height, _scroll.Viewport.Height);

    private void ScrollToEnd()
    {
        _openConversationAtTheEnd = false;
        _followingBottom = true;
        ShowNewMessages(false);
        if (MessageList.ItemCount == 0)
            return;
        MessageList.ScrollIntoView(MessageList.ItemCount - 1);
        // A second pass after layout: the newest item's height is only known once it is realised.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (MessageList.ItemCount > 0)
                MessageList.ScrollIntoView(MessageList.ItemCount - 1);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void ShowNewMessages(bool show) => NewMessagesButton.IsVisible = show;

    private void OnNewMessagesClick(object? sender, RoutedEventArgs e) => ScrollToEnd();

    /// <summary>Dialogs take the focus away from the conversation, so nothing new counts as read.</summary>
    private async Task WithDialogAsync(Func<Task> show)
    {
        _viewModel?.SetWindowActive(false);
        try
        {
            await show();
        }
        finally
        {
            _viewModel?.SetWindowActive(IsActive);
        }
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        _ = WithDialogAsync(async () =>
        {
            var window = new SettingsWindow(_viewModel.Chat, _viewModel.Settings);
            await window.ShowDialog(this);
        });
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) =>
        (Avalonia.Application.Current as App)?.ExitApplication();

    private void OnAboutClick(object? sender, RoutedEventArgs e) =>
        _ = WithDialogAsync(async () => await new AboutWindow(_viewModel?.Settings).ShowDialog(this));

    /// <summary>Asks the user how to resolve a name that already exists on disk.</summary>
    public async Task<LanMessenger.Core.Transfers.NameConflictDecision> AskNameConflictAsync(
        LanMessenger.Core.Transfers.NameConflictRequest request)
    {
        _viewModel?.SetWindowActive(false);
        try
        {
            var dialog = new NameConflictWindow(request);
            var decision = await dialog.ShowDialog<LanMessenger.Core.Transfers.NameConflictDecision?>(this);
            return decision ?? new LanMessenger.Core.Transfers.NameConflictDecision(
                LanMessenger.Core.Transfers.NameConflictAction.Skip);
        }
        finally
        {
            _viewModel?.SetWindowActive(IsActive);
        }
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
                Text = LanMessenger.Core.Instance.StartupError.Describe(exception, port) +
                       "\n\nCheck the log in the app data folder (logs/messenger-*.log).",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            }
        };
    }
}

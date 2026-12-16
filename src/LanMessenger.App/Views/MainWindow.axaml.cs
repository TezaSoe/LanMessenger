using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using LanMessenger.Core.Emoji;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LanMessenger.App.Services;
using LanMessenger.App.ViewModels;
using LanMessenger.Core.Presence;
using Presence = LanMessenger.Core.Presence;

namespace LanMessenger.App.Views;

public partial class MainWindow : Window
{
    private readonly LanMessenger.Core.Startup.IStartupRegistrar? _startup;
    private MainViewModel? _viewModel;
    private ScrollViewer? _scroll;
    private bool _openConversationAtTheEnd;
    private bool _followingBottom = true;
    private bool _loadingOlder;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(LanMessenger.Core.Startup.IStartupRegistrar? startup = null, string? dataFolder = null)
    {
        _startup = startup;
        _dataFolder = dataFolder ?? AppInfo.DataFolder;
        InitializeComponent();
        Activated += (_, _) => _viewModel?.SetWindowActive(true);
        Deactivated += (_, _) => _viewModel?.SetWindowActive(false);
        ExportFrom.SelectedDate = DateTimeOffset.Now.AddDays(-30);
        ExportTo.SelectedDate = DateTimeOffset.Now;
        AddHandler(KeyDownEvent, OnPasteFiles, RoutingStrategies.Tunnel);
        BuildEmojiPicker();
    }

    private readonly string _dataFolder;
    private RecentEmojiStore? _recentEmoji;
    private bool _emojiFlyoutHooked;

    /// <summary>
    /// Fills the emoji flyout: a Recent row of the last used emoji followed by the categories. Emoji
    /// are drawn as text with the system's emoji font. Clicks insert through
    /// <see cref="InsertEmojiAtCaret"/> and leave the flyout open; Escape or a click outside closes it
    /// and returns the focus to the message box (a flyout with ShowMode Standard does that for us).
    /// </summary>
    internal void BuildEmojiPicker()
    {
        var flyout = this.FindControl<Button>("EmojiButton")?.Flyout as Flyout;
        var panel = ((flyout?.Content as Border)?.Child as ScrollViewer)?.Content as StackPanel;
        if (panel is null || flyout is null)
            return;

        _recentEmoji = new RecentEmojiStore(_dataFolder);
        panel.Children.Clear();
        var recent = _recentEmoji.LoadAsync().GetAwaiter().GetResult();
        if (recent.Count > 0)
        {
            var header = new TextBlock
            {
                Text = "Recent",
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                FontSize = 11,
                Opacity = 0.7
            };
            panel.Children.Add(header);
            panel.Children.Add(EmojiRow(recent));
        }

        foreach (var (category, emoji) in EmojiCatalog.Categories)
        {
            var header = new TextBlock
            {
                Text = category,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                FontSize = 11,
                Opacity = 0.7
            };
            panel.Children.Add(header);
            panel.Children.Add(EmojiRow(emoji));
        }

        if (_emojiFlyoutHooked)
            return;
        _emojiFlyoutHooked = true;
        flyout.Opened += (_, _) =>
        {
            var box = this.FindControl<TextBox>("ComposeBox");
            _ = box?.Focus();
        };
        // Escape or a click outside closed it: typing continues in the message box.
        flyout.Closed += (_, _) =>
        {
            var box = this.FindControl<TextBox>("ComposeBox");
            _ = box?.Focus();
        };
    }

    private StackPanel EmojiRow(IReadOnlyList<string> emoji)
    {
        var wrap = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        var row = new StackPanel { Spacing = 2 };
        row.Children.Add(wrap);
        foreach (var item in emoji)
        {
            var button = new Button
            {
                Content = item,
                FontSize = 20,
                Padding = new Thickness(2),
                MinWidth = 36,
                MinHeight = 32,
                Background = Avalonia.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            button.Click += (_, _) =>
            {
                var box = this.FindControl<TextBox>("ComposeBox");
                if (box is null)
                    return;
                InsertEmojiAtCaret(box, item);
                _ = TrackRecentEmojiAsync(item);
            };
            wrap.Children.Add(button);
        }

        return row;
    }

    private async Task TrackRecentEmojiAsync(string emoji)
    {
        if (_recentEmoji is null)
            return;
        await _recentEmoji.AddAsync(emoji).ConfigureAwait(false);
        // Rebuild so the Recent row follows the newest pick.
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(BuildEmojiPicker);
    }

    /// <summary>
    /// Inserts an emoji as one text edit: it replaces the selection when there is one, otherwise it
    /// goes in at the caret, and the rest of the draft is kept. Because the edit goes through the
    /// TextBox's own text machine, it can be undone with Ctrl+Z together with typed text.
    /// </summary>
    internal static void InsertEmojiAtCaret(TextBox box, string emoji)
    {
        box.Focus();
        // Route it through the TextBox's text input path: it replaces the selection, inserts at the
        // caret and records one undo step.
        box.RaiseEvent(new TextInputEventArgs
        {
            RoutedEvent = InputElement.TextInputEvent,
            Text = emoji,
            Source = box
        });
    }

    /// <summary>
    /// ⌘V / Ctrl+V. The key is marked handled before the first await, so the focused TextBox never also
    /// inserts text for a file or image paste. Then, in order of priority: files (kept at their original
    /// paths), non-empty text (pasted once by the focused box, undo included), a clipboard image (saved
    /// as a PNG and attached).
    /// </summary>
    private void OnPasteFiles(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.V ||
            !(e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) ||
            _viewModel is null)
            return;

        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is not { } clipboard)
            return;

        e.Handled = true;
        _ = PasteFromClipboardAsync(clipboard, top.FocusManager?.GetFocusedElement());
    }

    private async Task PasteFromClipboardAsync(IClipboard clipboard, IInputElement? focused)
    {
        var viewModel = _viewModel;
        if (viewModel is null)
            return;
        try
        {
            var paths = new List<string>();
            if (await clipboard.TryGetFilesAsync() is { Length: > 0 } files)
                paths.AddRange(files.Select(item => item.TryGetLocalPath()).OfType<string>());

            var text = paths.Count == 0 ? await clipboard.TryGetTextAsync() : null;
            if (text is not null && !string.IsNullOrWhiteSpace(text))
            {
                // Text that is a list of existing paths attaches those files; any other text is a message.
                paths.AddRange(ClipboardPaste.ExistingPaths(text));
            }

            if (paths.Count > 0)
            {
                // Originals, exactly as drag and drop: nothing is copied, renamed or moved.
                viewModel.StagePaths(paths);
                return;
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                PasteText(focused);
                return;
            }

            if (await clipboard.TryGetBitmapAsync() is { } bitmap)
                await AttachBitmapAsync(bitmap);
        }
        catch (Exception ex)
        {
            viewModel.StatusText = $"Could not paste: {ex.Message}";
        }
    }

    private static void PasteText(IInputElement? focused)
    {
        var box = focused as TextBox ??
                  (focused as Visual)?.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        // The box pastes the clipboard itself, so the text lands once and Ctrl+Z undoes it.
        box?.Paste();
    }

    private async Task AttachBitmapAsync(Bitmap bitmap)
    {
        byte[] png;
        try
        {
            // Encoding a clipboard image is slow enough to freeze the window; keep it off the UI thread.
            png = await Task.Run(() =>
            {
                using var stream = new MemoryStream();
                bitmap.Save(stream);
                return stream.ToArray();
            });
        }
        catch (Exception ex)
        {
            if (_viewModel is not null)
                _viewModel.StatusText = $"Could not read the pasted image: {ex.Message}";
            return;
        }
        finally
        {
            bitmap.Dispose();
        }

        if (_viewModel is not null)
            await _viewModel.AddPastedImageAsync(png, DateTimeOffset.Now);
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

        if (e.OffsetDelta.Y < 0 && _scroll.Offset.Y <= 2)
            _ = LoadOlderAsync();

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

    private async Task LoadOlderAsync()
    {
        if (_loadingOlder || _scroll is null || _viewModel is null || !_viewModel.CanLoadOlder ||
            _scroll.Offset.Y > 4)
            return;

        _loadingOlder = true;
        var oldExtent = _scroll.Extent.Height;
        try
        {
            if (!await _viewModel.LoadOlderAsync())
                return;
            // Wait for layout to realize the prepended rows, then shift by the height they added:
            // the reader keeps looking at the same message instead of jumping to the top.
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                static () => { }, Avalonia.Threading.DispatcherPriority.Loaded);
            var added = _scroll.Extent.Height - oldExtent;
            if (added > 0)
                _scroll.Offset = new Avalonia.Vector(_scroll.Offset.X, _scroll.Offset.Y + added);
        }
        finally
        {
            _loadingOlder = false;
        }
    }

    private async void ApplyRange_Click(object? sender, RoutedEventArgs e) => await ApplyRangeAsync();

    private async void ClearRange_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        RangeFromPicker.SelectedDate = null;
        RangeToPicker.SelectedDate = null;
        await _viewModel.ClearRangeCommand.ExecuteAsync(null);
        ScrollToEnd();
    }

    /// <summary>A chosen day rebuilds the timeline at once; the Apply button re-runs the same thing.</summary>
    private async void RangeDate_Changed(object? sender, SelectionChangedEventArgs e) => await ApplyRangeAsync();

    private async Task ApplyRangeAsync()
    {
        if (_viewModel is null)
            return;
        _viewModel.RangeFrom = RangeFromPicker.SelectedDate;
        _viewModel.RangeTo = RangeToPicker.SelectedDate;
        await _viewModel.ApplyRangeCommand.ExecuteAsync(null);
        ScrollToEnd();
    }

    private async void ExportTxt_Click(object? sender, RoutedEventArgs e) => await ExportAsync(csv: false);

    private async void ExportCsv_Click(object? sender, RoutedEventArgs e) => await ExportAsync(csv: true);

    private async Task ExportAsync(bool csv)
    {
        if (_viewModel?.SelectedPeer is null || StorageProvider is null)
            return;

        var from = ExportFrom.SelectedDate ?? DateTimeOffset.Now.AddDays(-30);
        var to = ExportTo.SelectedDate ?? DateTimeOffset.Now;
        var extension = csv ? "csv" : "txt";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export conversation",
            SuggestedFileName = $"conversation-{_viewModel.SelectedPeer.Name}-{DateTime.Now:yyyy-MM-dd}.{extension}",
            DefaultExtension = extension,
            FileTypeChoices =
            [
                new FilePickerFileType(csv ? "CSV" : "Text") { Patterns = [$"*.{extension}"] }
            ]
        });
        if (file is null)
            return;

        var text = await _viewModel.BuildExportAsync(from, to, csv);
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text);
    }

    private void OnNewMessagesClick(object? sender, RoutedEventArgs e) => ScrollToEnd();

    /// <summary>Dialogs take the focus away from the conversation, so nothing new counts as read.</summary>
    private async void SetNickname_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: PeerViewModel peer } || _viewModel is null)
            return;
        await WithDialogAsync(async () =>
        {
            var nickname = await NicknameWindow.AskAsync(this, peer.Nickname);
            if (nickname is not null)
                await _viewModel.SetNicknameAsync(peer.NodeId, nickname);
        });
    }

    private async void ClearNickname_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: PeerViewModel peer } || _viewModel is null)
            return;
        await _viewModel.SetNicknameAsync(peer.NodeId, null);
    }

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
            var window = new SettingsWindow(_viewModel.Chat, _viewModel.Settings, _startup);
            await window.ShowDialog(this);
            _viewModel.RefreshSelfStatus();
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
        _viewModel.StagePaths(paths);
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
        _viewModel.StagePaths(paths);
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
        _viewModel.StagePaths(paths);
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

    private async void CopyMessage_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { CommandParameter: MessageViewModel message })
            await CopyTextAsync(message.Text);
    }

    private async void CopySelected_Click(object? sender, RoutedEventArgs e) =>
        await CopySelectedAsync();

    private async void OnMessageListKeyDown(object? sender, KeyEventArgs e)
    {
        var copyModifier = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                           e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key != Key.C || !copyModifier)
            return;
        e.Handled = true;
        await CopySelectedAsync();
    }

    private async Task CopySelectedAsync()
    {
        var selected = MessageList.SelectedItems?.Cast<object>().ToList() ?? [];
        await CopyTextAsync(MainViewModel.ClipboardText(selected));
    }

    private async Task CopyTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
    }

    /// <summary>A click on the presence menu beside the user's own name sets the mode at once.</summary>
    private async void OnPresenceModeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || _viewModel is null)
            return;
        var mode = tag switch
        {
            "Active" => Presence.PresenceMode.Active,
            "Busy" => Presence.PresenceMode.Busy,
            "Idle" => Presence.PresenceMode.Idle,
            _ => Presence.PresenceMode.Automatic
        };
        await _viewModel.SetSelfPresenceModeAsync(mode);
    }

    public void ShowStartupError(Exception exception, int? port = null)
    {        Title = "LAN Messenger — start failed";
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

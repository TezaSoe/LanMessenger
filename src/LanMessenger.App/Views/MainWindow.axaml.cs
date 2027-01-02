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
        SizeChanged += (_, e) => UpdateHeaderLabels(e.NewSize.Width);
    }

    /// <summary>From this window width on, the full button labels fit beside a readable status line.</summary>
    private const double FullHeaderLabelsFrom = 960;

    /// <summary>
    /// Only the words change with the width. The buttons keep their font, padding and height.
    /// </summary>
    private void UpdateHeaderLabels(double width)
    {
        var full = width >= FullHeaderLabelsFrom;
        Label(AttachFilesButton, "Attach files…", "Files…", "Attach files");
        Label(AttachFolderButton, "Attach folder…", "Folder…", "Attach a folder");
        Label(RetryButton, "Retry queue", "Retry", "Retry queued messages");
        Label(SettingsButton, "Settings", "Settings", "Open settings");

        void Label(Button button, string fullText, string shortText, string tip)
        {
            button.Content = full ? fullText : shortText;
            ToolTip.SetTip(button, full ? null : tip);
        }
    }

    private readonly string _dataFolder;
    private RecentEmojiStore? _recentEmoji;
    private Decorator? _recentEmojiHost;

    /// <summary>
    /// Connects the emoji flyout. Its content is made when it first opens, so the hundreds of buttons
    /// cost nothing at startup. A click inserts through <see cref="InsertEmojiAtCaret"/> and leaves
    /// the flyout open; the focus stays in the message box.
    /// </summary>
    private void BuildEmojiPicker()
    {
        if (EmojiButton.Flyout is not Flyout flyout)
            return;
        flyout.Opening += (_, _) => FillEmojiPicker(flyout);
        flyout.Opened += (_, _) => ComposeBox.Focus();
        // A click outside or Escape closed it: typing continues in the message box.
        flyout.Closed += (_, _) => ComposeBox.Focus();
        // The focus is in the message box, outside the flyout, so the flyout never sees this key.
        AddHandler(KeyDownEvent, OnEscapeClosesEmoji, RoutingStrategies.Tunnel);
    }

    private void OnEscapeClosesEmoji(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || EmojiButton.Flyout is not { IsOpen: true } flyout)
            return;
        flyout.Hide();
        e.Handled = true;
    }

    private void FillEmojiPicker(Flyout flyout)
    {
        if (((flyout.Content as Border)?.Child as ScrollViewer)?.Content is not StackPanel panel)
            return;

        if (_recentEmojiHost is null)
        {
            _recentEmoji = new RecentEmojiStore(_dataFolder);
            _recentEmojiHost = new Decorator();
            panel.Children.Add(_recentEmojiHost);
            foreach (var (category, emoji) in EmojiCatalog.Categories)
            {
                panel.Children.Add(EmojiHeader(category));
                panel.Children.Add(EmojiRow(emoji));
            }
        }

        // Read again at every opening, not at every click: the buttons must not move under the pointer
        // while several emoji are picked.
        var recent = _recentEmoji!.LoadAsync().GetAwaiter().GetResult();
        _recentEmojiHost.IsVisible = recent.Count > 0;
        _recentEmojiHost.Child = recent.Count == 0
            ? null
            : new StackPanel { Spacing = 6, Children = { EmojiHeader("Recent"), EmojiRow(recent) } };
    }

    private static TextBlock EmojiHeader(string text) => new()
    {
        Text = text,
        FontWeight = Avalonia.Media.FontWeight.SemiBold,
        FontSize = 11,
        Opacity = 0.7
    };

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
                _ = _recentEmoji?.AddAsync(item);
            };
            wrap.Children.Add(button);
        }

        return row;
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
        viewModel.RangeShown += OnRangeShown;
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

        // The panel under the title was opened, or the window got lower: the newest message stays in view.
        if (e.ViewportDelta.Y != 0 && _followingBottom)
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

    internal void ShowNewestMessage() => ScrollToEnd();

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

    private async void ClearRange_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;
        await _viewModel.ClearRangeCommand.ExecuteAsync(null);
        ScrollToEnd();
    }

    private void OnRangeShown(object? sender, EventArgs e)
    {
        RangeFromPicker.SelectedDate = _viewModel?.RangeFrom?.LocalDateTime.Date;
        RangeToPicker.SelectedDate = _viewModel?.RangeTo?.LocalDateTime.Date;
    }

    /// <summary>A chosen day filters only with Apply; a message about the old dates is out of date now.</summary>
    private void RangeDate_Changed(object? sender, SelectionChangedEventArgs e)
    {
        // The picker reports a day a little later, possibly after Apply has already judged it.
        if (_viewModel is not null &&
            (_viewModel.RangeFrom?.Date != RangeFromPicker.SelectedDate?.Date ||
             _viewModel.RangeTo?.Date != RangeToPicker.SelectedDate?.Date))
            _viewModel.RangeError = "";
    }

    private async void ApplyRange_Click(object? sender, RoutedEventArgs e)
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

    /// <summary>
    /// The arrow keys pass over a row that is not focusable, so they go from the online peers to the
    /// offline ones, and the "OFFLINE" caption does not light up under the pointer.
    /// </summary>
    private void OnPeerRowPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        var item = PeerList.Items[e.Index];
        e.Container.Focusable = item is PeerViewModel;
        e.Container.IsHitTestVisible = item is not OfflineHeaderViewModel;
    }

    /// <summary>Asks first: the peer goes to "Hidden", the messages stay.</summary>
    private async void RemoveFromList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: PeerViewModel peer } || _viewModel is null)
            return;
        await WithDialogAsync(async () =>
        {
            if (await ConfirmWindow.AskAsync(this, "Remove from list", $"Remove {peer.Name} from the list?",
                    $"The messages stay saved and come back when {peer.Name} is online again.", "Remove"))
                await _viewModel.RemoveFromListAsync(peer);
        });
    }

    private async void ShowInList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { CommandParameter: PeerViewModel peer } && _viewModel is not null)
            await _viewModel.ShowInListAsync(peer);
    }

    /// <summary>The macOS menu bar stays usable while a dialog is open; bring that dialog forward instead.</summary>
    private bool ActivateOpenDialog()
    {
        if (OwnedWindows.LastOrDefault() is not { } dialog)
            return false;
        dialog.Activate();
        return true;
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => ShowSettings();

    internal void ShowSettings()
    {
        if (_viewModel is null || ActivateOpenDialog())
            return;
        _ = WithDialogAsync(async () =>
        {
            var window = new SettingsWindow(_viewModel.Chat, _viewModel.Chat.Settings, _startup);
            await window.ShowDialog(this);
            _viewModel.RefreshSelfStatus();
        });
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) =>
        (Avalonia.Application.Current as App)?.ExitApplication();

    private void OnAboutClick(object? sender, RoutedEventArgs e) => ShowAbout();

    internal void ShowAbout()
    {
        if (ActivateOpenDialog())
            return;
        _ = WithDialogAsync(async () =>
        {
            var window = new AboutWindow(_viewModel?.Settings);
            window.LimitHeightTo(Screens.ScreenFromWindow(this));
            await window.ShowDialog(this);
        });
    }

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
            // Nobody reads a conversation in the tray, whether or not the system reports the focus loss.
            _viewModel.SetWindowActive(false);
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

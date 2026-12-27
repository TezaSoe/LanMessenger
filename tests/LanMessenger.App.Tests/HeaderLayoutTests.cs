using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Avalonia.Threading;
using LanMessenger.App.Services;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Storage;
using Xunit;

namespace LanMessenger.App.Tests;

/// <summary>
/// The four header buttons must stay fully visible at the minimum window width, whatever the status
/// line or the update notice says.
/// </summary>
public class HeaderLayoutTests
{
    private const string LongStatus =
        "File offer failed: the peer closed the connection while Alice was still sending the third of " +
        "four attachments, so the transfer was cancelled and will be retried from the queue.";

    [AvaloniaTheory]
    [InlineData(820)]
    [InlineData(1020)]
    public void Header_buttons_stay_visible_and_clear_of_the_status_text(int width)
    {
        var settings = new AppSettings { UserName = "Ada" };
        var chat = new HeaderChat(settings);
        var viewModel = new MainViewModel(chat, settings);
        var window = new MainWindow { Width = width, Height = 700, DataContext = viewModel };
        window.Show();
        viewModel.StatusText = LongStatus;
        viewModel.ReportUpdateAvailable("v9.9.9");
        Dispatcher.UIThread.RunJobs();

        var buttons = new[] { "AttachFilesButton", "AttachFolderButton", "RetryButton", "SettingsButton" }
            .Select(name => window.FindControl<Avalonia.Controls.Button>(name)).ToList();
        Assert.All(buttons, button => Assert.NotNull(button));

        var notice = window.FindControl<Avalonia.Controls.TextBlock>("UpdateNoticeText");
        var status = window.FindControl<Avalonia.Controls.TextBlock>("StatusTextBlock");
        Assert.NotNull(notice);
        Assert.NotNull(status);
        Assert.True(notice.IsVisible, "the update notice should be showing");
        Assert.True(window.Content is Control root && root.Bounds.Width <= window.ClientSize.Width + 0.5,
            $"content width {((Control)window.Content!).Bounds.Width}, client {window.ClientSize.Width}");

        var statusBounds = BoundsInWindow(status, window);
        var panel = (Avalonia.Controls.Control)buttons[0]!.Parent!;
        Assert.True(panel.Bounds.Right <= window.ClientSize.Width,
            $"buttons panel {panel.Bounds} at {width}; buttons " +
            string.Join(", ", buttons.Select(b => $"{b!.Name}={b.Bounds.Width}")) +
            $"; status {statusBounds}, root {((Control)window.Content!).Bounds}");
        foreach (var button in buttons)
        {
            Assert.NotNull(button);
            Assert.True(button.IsVisible, $"{button.Name} is not visible at {width} px");
            var bounds = BoundsInWindow(button, window);
            Assert.True(bounds.X >= 0, $"{button.Name} starts left of the window at {width} px: {bounds.X}");
            Assert.True(bounds.Right <= window.ClientSize.Width + 0.5,
                $"{button.Name} is clipped at {width} px: {bounds}, status {statusBounds}, " +
                $"root {((Control)window.Content!).Bounds}, client {window.ClientSize}");
            Assert.True(bounds.Y >= 0 && bounds.Bottom <= window.ClientSize.Height + 0.5,
                $"{button.Name} is outside the window vertically at {width} px");
            Assert.False(bounds.Intersects(statusBounds),
                $"{button.Name} overlaps the status text at {width} px");
            Assert.True(bounds.Left >= statusBounds.Right - 0.5,
                $"{button.Name} starts before the status text ends at {width} px");
        }

        Assert.True(status.TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis,
            "the status text must end in an ellipsis");
        Assert.Equal(LongStatus, Avalonia.Controls.ToolTip.GetTip(status));

        window.Close();
    }

    [AvaloniaFact]
    public void Header_labels_follow_the_width_and_the_button_height_does_not()
    {
        var settings = new AppSettings { UserName = "Ada" };
        var window = new MainWindow
        {
            Width = 1020, Height = 700, DataContext = new MainViewModel(new HeaderChat(settings), settings)
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var buttons = new[] { "AttachFilesButton", "AttachFolderButton", "RetryButton", "SettingsButton" }
            .Select(name => window.FindControl<Button>(name)!).ToList();

        Assert.Equal("Attach files…|Attach folder…|Retry queue|Settings",
            string.Join("|", buttons.Select(b => b.Content)));
        Assert.All(buttons, b => Assert.Null(ToolTip.GetTip(b)));
        var height = buttons[0].Bounds.Height;
        Assert.True(height >= 30, $"height {height}");

        window.Width = 820;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Files…|Folder…|Retry|Settings", string.Join("|", buttons.Select(b => b.Content)));
        Assert.All(buttons, b => Assert.False(string.IsNullOrEmpty(ToolTip.GetTip(b) as string)));
        Assert.All(buttons, b => Assert.Equal(height, b.Bounds.Height));

        window.Width = 1020;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Attach files…", buttons[0].Content);
        Assert.Null(ToolTip.GetTip(buttons[0]));
        window.Close();
    }

    private static Avalonia.Rect BoundsInWindow(Avalonia.Controls.Control control, Avalonia.Controls.Window window)
    {
        var topLeft = control.TranslatePoint(new Avalonia.Point(0, 0), window);
        Assert.NotNull(topLeft);
        return new Avalonia.Rect(topLeft.Value, control.Bounds.Size);
    }

    private sealed class HeaderChat(AppSettings settings) : IChatService
    {
#pragma warning disable CS0067
        public event EventHandler<PeerChange>? PeerChanged;
        public event EventHandler<ChatMessage>? MessageReceived;
        public event EventHandler<MessageStateChanged>? MessageStateChanged;
        public event EventHandler<FileOfferDto>? FileOfferReceived;
        public event EventHandler<TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

        public PeerInfo Self { get; } = new()
        {
            NodeId = "self", UserName = "Ada", HostName = "box", Os = "Linux",
            AppVersion = AppInfo.Version
        };

        public PeerRegistry Peers { get; } = new();
        public AppSettings Settings { get; } = settings;

        public Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text,
            CancellationToken ct = default, DateTimeOffset? sentUtc = null) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>([]);

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);

        public Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TransferRecord>>([]);
        public bool IsTransferHeld(Guid transferId) => false;

        public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds,
            IEnumerable<string> paths, CancellationToken ct = default, DateTimeOffset? createdUtc = null,
            Action<string>? onMissingSource = null) =>
            Task.FromResult<IReadOnlyList<FileOfferDto>>([]);

        public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public void CancelTransfer(Guid transferId) { }
        public Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode, CancellationToken ct = default) => Task.CompletedTask;
    }
}

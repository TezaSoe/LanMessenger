using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Messenger.App.Views;
using Xunit;

namespace Messenger.App.Tests;

public class MainWindowTests
{
    [AvaloniaFact]
    public void MainWindow_loads_its_xaml_and_exposes_the_message_list()
    {
        var window = new MainWindow();

        Assert.NotNull(window.Content);
        Assert.NotNull(window.FindControl<ListBox>("MessageList"));
    }

    [AvaloniaFact]
    public void Application_is_named_LAN_Messenger()
    {
        // The macOS firewall prompt showed "Avalonia Application"; the platform takes this name.
        Assert.Equal("LAN Messenger", Application.Current!.Name);
    }

    [AvaloniaFact]
    public void Running_instance_dialog_names_the_version_and_defaults_to_show_it()
    {
        var window = new RunningInstanceWindow(new Messenger.Core.Instance.RunningInstance("0.4.2", 4242));
        window.Show();

        Assert.Contains("0.4.2", window.FindControl<TextBlock>("PromptText")!.Text!);
        Assert.Contains("already running", window.FindControl<TextBlock>("PromptText")!.Text!);
        Assert.True(window.FindControl<Button>("ShowButton")!.IsDefault);
        Assert.Equal(Messenger.Core.Instance.InstanceAction.Cancel, window.Action);

        window.FindControl<Button>("ShowButton")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(Messenger.Core.Instance.InstanceAction.Show, window.Action);
    }

    [AvaloniaFact]
    public void Running_instance_dialog_can_ask_for_a_restart()
    {
        var window = new RunningInstanceWindow(new Messenger.Core.Instance.RunningInstance("0.4.2", 4242));
        window.Show();

        window.FindControl<Button>("RestartButton")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(Messenger.Core.Instance.InstanceAction.Restart, window.Action);
    }

    [Fact]
    public void Transfer_progress_updates_the_size_label_and_the_bar()
    {
        var transfer = new Messenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "Screenshot.png", "Alice", incoming: true)
        {
            TotalBytes = 964_400
        };
        var raised = new List<string?>();
        transfer.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        transfer.BytesTransferred = 482_200;

        // Without the label notification the bar fills while the text stays at "0 B / 964.4 KB".
        Assert.Contains(nameof(Messenger.App.ViewModels.TransferViewModel.SizeLabel), raised);
        Assert.Equal(50, Math.Round(transfer.Progress));
        Assert.Equal("470.9 KB / 941.8 KB", transfer.SizeLabel);
    }

    [Fact]
    public void Completed_received_transfer_offers_the_saved_path()
    {
        var launcher = new RecordingLauncher();
        var transfer = new Messenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "notes.txt", "Alice", incoming: true, launcher)
        {
            TotalBytes = 1024,
            BytesTransferred = 1024,
            State = "completed",
            SavedPath = "/home/alice/Downloads/LanMessenger/Alice/notes.txt"
        };

        Assert.True(transfer.CanOpenSavedPath);
        Assert.Contains("/Downloads/LanMessenger/Alice/notes.txt", transfer.SavedPath);

        transfer.OpenSavedPathCommand.Execute(null);
        transfer.ShowSavedPathInFolderCommand.Execute(null);
        Assert.Equal(transfer.SavedPath, launcher.Opened);
        Assert.Equal(transfer.SavedPath, launcher.Revealed);
    }

    [Fact]
    public void Sender_side_completed_transfer_has_no_open_action()
    {
        var transfer = new Messenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "notes.txt", "Bob", incoming: false)
        {
            TotalBytes = 1024,
            State = "completed",
            SavedPath = null
        };

        Assert.False(transfer.CanOpenSavedPath);
    }

    private sealed class RecordingLauncher : Messenger.App.Services.IFileLauncher
    {
        public string? Opened { get; private set; }
        public string? Revealed { get; private set; }

        public void Open(string path) => Opened = path;
        public void ShowInFolder(string path) => Revealed = path;
    }

    private sealed class FakeChat : Messenger.Core.Hosting.IChatService
    {
#pragma warning disable CS0067 // the interface requires these events; no test raises them
        public Messenger.Core.Models.PeerInfo Self => null!;
        public Messenger.Core.Peers.PeerRegistry Peers => null!;
        public Messenger.Core.AppSettings Settings => null!;

        public event EventHandler<Messenger.Core.Peers.PeerChange>? PeerChanged;
        public event EventHandler<Messenger.Core.Models.ChatMessage>? MessageReceived;
        public event EventHandler<Messenger.Core.Models.MessageStateChanged>? MessageStateChanged;
        public event EventHandler<Messenger.Core.Hubs.FileOfferDto>? FileOfferReceived;
        public event EventHandler<Messenger.Core.Hubs.TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

        public Task<IReadOnlyList<Messenger.Core.Models.ChatMessage>> SendTextAsync(
            IEnumerable<string> peerNodeIds, string text, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Messenger.Core.Models.ChatMessage>>([]);

        public Task<IReadOnlyList<Messenger.Core.Models.ChatMessage>> GetConversationAsync(
            string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Messenger.Core.Models.ChatMessage>>([]);

        public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<Messenger.Core.Hubs.FileOfferDto>> SendFilesAsync(
            IEnumerable<string> peerNodeIds, IEnumerable<string> paths, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Messenger.Core.Hubs.FileOfferDto>>([]);

        public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public void CancelTransfer(Guid transferId) { }
        public Task SaveSettingsAsync(Messenger.Core.AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }
}

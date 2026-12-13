using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Messenger.App.Views;
using System.Reflection;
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
            new FakeChat(), Guid.NewGuid(), "Screenshot.png", "Alice", "peer-1", true, DateTimeOffset.Now)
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
        var path = Path.Combine(Path.GetTempPath(), "lanmessenger-tests", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "test");
        try
        {
            var transfer = new Messenger.App.ViewModels.TransferViewModel(
                new FakeChat(), Guid.NewGuid(), "notes.txt", "Alice", "peer-1", true, DateTimeOffset.Now, launcher)
            {
                TotalBytes = 1024,
                BytesTransferred = 1024,
                State = "completed",
                SavedPath = path
            };

            Assert.True(transfer.CanShowInFolder);

            transfer.ShowSavedPathInFolderCommand.Execute(null);
            Assert.Equal(transfer.SavedPath, launcher.Revealed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Moved_saved_file_shows_file_not_found_instead_of_show_in_folder()
    {
        var transfer = new Messenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "notes.txt", "Alice", "peer-1", true, DateTimeOffset.Now)
        {
            TotalBytes = 1024,
            BytesTransferred = 1024,
            State = "completed",
            SavedPath = "/nonexistent/lanmessenger/notes.txt"
        };

        Assert.False(transfer.CanShowInFolder);
        Assert.True(transfer.SavedFileMissing);
    }

    [Fact]
    public void ToLine_lists_ticked_peers_then_the_selection()
    {
        var vm = new Messenger.App.ViewModels.MainViewModel(new FakeChat(), new Messenger.Core.AppSettings());

        Assert.Equal("To: (select a peer)", vm.ToLine);

        var bob = new Messenger.App.ViewModels.PeerViewModel(new Messenger.Core.Models.PeerInfo
        {
            NodeId = "bob", UserName = "Bob", HostName = "bob-host"
        });
        vm.Peers.Add(bob);
        vm.ToggleRecipientCommand.Execute(bob);
        Assert.Equal("To: Bob", vm.ToLine);
    }

    [Fact]
    public void Sender_side_completed_transfer_has_no_open_action()
    {
        var transfer = new Messenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "notes.txt", "Bob", "peer-1", false, DateTimeOffset.Now)
        {
            TotalBytes = 1024,
            State = "completed",
            SavedPath = null
        };

        Assert.False(transfer.CanShowInFolder);
    }

    [AvaloniaFact]
    public void Reopen_activation_brings_the_hidden_main_window_back()
    {
        // macOS activates the running app instead of starting a second process, so the app must
        // handle its own activation and route it through the same show path as the "Show it" reply.
        var window = new MainWindow();
        window.Show();
        window.Hide();
        Assert.False(window.IsVisible);

        var handle = typeof(App).GetMethod("HandleActivation",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.NotNull(handle);
        handle!.Invoke(null, [Avalonia.Controls.ApplicationLifetimes.ActivationKind.Reopen, window]);

        Assert.True(window.IsVisible);
    }

    [AvaloniaFact]
    public void Reopen_reaches_the_window_through_the_platform_activation_source()
    {
        var window = new MainWindow();
        window.Show();
        window.Hide();
        Assert.False(window.IsVisible);

        var source = new FakeActivationSource();
        using var subscription = App.AttachActivationHandling(window, source);
        Assert.NotNull(subscription);

        source.Raise(ActivationKind.Reopen);

        Assert.True(window.IsVisible);
        Assert.True(source.LeftBackground, "a Dock click must bring the app out of the background too");
    }

    [AvaloniaFact]
    public void Activation_is_taken_from_the_application_feature_not_the_desktop_lifetime()
    {
        // Avalonia 12 exposes IActivatableLifetime as an application feature and the classic desktop
        // lifetime does not implement it: reading it from the lifetime (the old startup code) yields
        // null, so no handler was ever attached and the Dock click did nothing.
        var application = Application.Current!;
        Assert.IsNotAssignableFrom<Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime>(
            application.ApplicationLifetime);
        Assert.Same(App.ActivatableLifetime(application),
            application.TryGetFeature(typeof(Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime)));
        Assert.Equal(App.ActivationSource(application) is not null, App.ActivatableLifetime(application) is not null);
    }

    [AvaloniaFact]
    public void Without_a_platform_activation_source_nothing_is_attached()
    {
        var window = new MainWindow();

        Assert.Null(App.AttachActivationHandling(window, null));
    }

    private sealed class FakeActivationSource : Messenger.App.Services.IActivationSource
    {
        private readonly List<Action<ActivationKind>> _handlers = [];

        public bool LeftBackground { get; private set; }

        public IDisposable Subscribe(Action<ActivationKind> onActivated)
        {
            _handlers.Add(onActivated);
            return new Unsubscribe(() => _handlers.Remove(onActivated));
        }

        public bool TryLeaveBackground()
        {
            LeftBackground = true;
            return true;
        }

        public void Raise(ActivationKind kind)
        {
            foreach (var handler in _handlers.ToList())
                handler(kind);
        }

        private sealed class Unsubscribe(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }

    [Fact]
    public void Executable_is_named_LanMessenger_with_windows_file_metadata()
    {
        var assembly = typeof(App).Assembly;

        Assert.Equal("LanMessenger", assembly.GetName().Name);
        Assert.Equal("LAN Messenger",
            assembly.GetCustomAttribute<System.Reflection.AssemblyProductAttribute>()?.Product);
        Assert.Equal("LAN Messenger",
            assembly.GetCustomAttribute<System.Reflection.AssemblyTitleAttribute>()?.Title);
        Assert.Equal("LAN Messenger",
            assembly.GetCustomAttribute<System.Reflection.AssemblyDescriptionAttribute>()?.Description);
        Assert.False(string.IsNullOrWhiteSpace(
            assembly.GetCustomAttribute<System.Reflection.AssemblyCopyrightAttribute>()?.Copyright));
        Assert.NotNull(assembly.GetName().Version);
    }

    private sealed class RecordingLauncher : Messenger.App.Services.IFileLauncher
    {
        public string? Revealed { get; private set; }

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

        public Task<IReadOnlyList<Messenger.Core.Storage.TransferRecord>> GetTransfersAsync(
            string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Messenger.Core.Storage.TransferRecord>>([]);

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

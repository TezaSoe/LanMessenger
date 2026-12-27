using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using LanMessenger.App.Services;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Updates;
using Xunit;

namespace LanMessenger.App.Tests;

public class VersionDisplayTests
{
    [AvaloniaFact]
    public void The_about_window_shows_the_version_from_the_assembly()
    {
        var window = new AboutWindow();
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var viewModel = Assert.IsType<AboutViewModel>(window.DataContext);
        Assert.Equal($"Version {AppInfo.Version}", viewModel.Version);
        Assert.Contains(AppInfo.Version, viewModel.Version);
        Assert.Contains("commit", viewModel.BuildLine);
        Assert.Equal(AppInfo.DataFolder, viewModel.DataFolder);

        var versionText = window.FindControl<TextBlock>("VersionText");
        Assert.NotNull(versionText);
        Assert.Equal($"Version {AppInfo.Version}", versionText!.Text);
    }

    [AvaloniaFact]
    public async Task The_status_line_ends_with_the_version()
    {
        var settings = new AppSettings();
        var viewModel = new MainViewModel(new FakeChat(), settings);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.EndsWith($"Linux", viewModel.SelfDetail);
        Assert.EndsWith($"v{AppInfo.Version}", viewModel.StatusText);
    }

    [Fact]
    public void An_available_update_is_reported()
    {
        var viewModel = new MainViewModel(new FakeChat(), new AppSettings());

        viewModel.ReportUpdateAvailable("1.2.0");

        Assert.True(viewModel.HasUpdateNotice);
        Assert.Equal("Update available: 1.2.0", viewModel.UpdateNotice);
    }

    [Fact]
    public async Task The_about_window_can_check_for_updates_on_demand()
    {
        var settings = new AppSettings();
        var viewModel = new AboutViewModel(settings, new SilentLauncher(), () =>
            new UpdateChecker(new HttpClient(new JsonHandler("""
                { "tag_name": "v99.0.0", "html_url": "https://example/r", "draft": false, "prerelease": false }
                """))));

        await viewModel.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal("Version 99.0.0 is available.", viewModel.UpdateMessage);
        Assert.NotNull(settings.LastUpdateCheckUtc);
    }

    private sealed class SilentLauncher : IUrlLauncher
    {
        public string? Opened { get; private set; }
        public void OpenUrl(string url) => Opened = url;
    }

    private sealed class JsonHandler : HttpMessageHandler
    {
        private readonly string _body;

        public JsonHandler(string body) => _body = body;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(_body, System.Text.Encoding.UTF8, "application/json")
            });
    }

    [Fact]
    public async Task Saving_settings_keeps_migrated_and_custom_ports()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lanmessenger-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "settings.json"),
                """
                { "UserName": "Ada", "GroupName": "Lab", "HubPort": 2426, "DiscoveryPort": 5000 }
                """, TestContext.Current.CancellationToken);
            var store = new JsonSettingsStore(directory);
            var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
            var chat = new SavingChat(store, loaded);

            var viewModel = new SettingsViewModel(chat, loaded);
            Assert.True(await viewModel.SaveAsync());

            var saved = await new JsonSettingsStore(directory).LoadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(DefaultPorts.Hub, saved.HubPort);
            Assert.Equal(5000, saved.DiscoveryPort);
            Assert.Equal(AppSettings.CurrentVersion, saved.SettingsVersion);
            Assert.Equal("Ada", saved.UserName);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
        }
    }

    private sealed class SavingChat(JsonSettingsStore store, AppSettings settings) : IChatService
    {
#pragma warning disable CS0067 // the interface requires these events; no test raises them
        public event EventHandler<PeerChange>? PeerChanged;
        public event EventHandler<ChatMessage>? MessageReceived;
        public event EventHandler<MessageStateChanged>? MessageStateChanged;
        public event EventHandler<FileOfferDto>? FileOfferReceived;
        public event EventHandler<TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

        public PeerInfo Self { get; } = new()
        {
            NodeId = "self",
            UserName = "Ada",
            HostName = "box",
            Os = "Linux",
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

        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) =>
            store.SaveAsync(settings, ct);

        public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeChat : IChatService
    {
#pragma warning disable CS0067 // the interface requires these events; no test raises them
        public event EventHandler<PeerChange>? PeerChanged;
        public event EventHandler<ChatMessage>? MessageReceived;
        public event EventHandler<MessageStateChanged>? MessageStateChanged;
        public event EventHandler<FileOfferDto>? FileOfferReceived;
        public event EventHandler<TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

        public PeerInfo Self { get; } = new()
        {
            NodeId = "self",
            UserName = "Ada",
            HostName = "box",
            Os = "Linux",
            AppVersion = AppInfo.Version
        };

        public PeerRegistry Peers { get; } = new();
        public AppSettings Settings { get; } = new();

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

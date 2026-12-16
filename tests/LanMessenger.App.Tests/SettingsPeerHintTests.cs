using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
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

public class SettingsPeerHintTests
{
    [Theory]
    [InlineData("10.0.0.9:24701")]
    [InlineData("10.0.0.9:2426")]
    public void A_peer_using_the_message_port_shows_a_hint_naming_the_entry(string entry)
    {
        var viewModel = CreateViewModel(manualPeers: entry);

        Assert.True(viewModel.HasManualPeerHint);
        Assert.StartsWith($"{entry}: this should be the discovery port (default 24700)", viewModel.ManualPeerHint);
        Assert.Contains("not the message port", viewModel.ManualPeerHint);
        Assert.Contains("leave the port out", viewModel.ManualPeerHint);
    }

    [Fact]
    public void A_peer_using_a_custom_message_port_shows_the_hint()
    {
        var settings = new AppSettings { UserName = "Ada", HubPort = 2500, ManualPeers = ["10.0.0.9:2500"] };
        var viewModel = new SettingsViewModel(new HintChat(settings), settings);

        Assert.True(viewModel.HasManualPeerHint);
        Assert.StartsWith("10.0.0.9:2500:", viewModel.ManualPeerHint);
    }

    [Theory]
    [InlineData("10.0.0.9")]
    [InlineData("10.0.0.9:24700")]
    [InlineData("10.0.0.9:3000")]
    [InlineData("")]
    [InlineData("not an address")]
    public void A_peer_without_a_message_port_shows_no_hint(string peers)
    {
        var viewModel = CreateViewModel(manualPeers: peers);

        Assert.False(viewModel.HasManualPeerHint);
        Assert.Equal("", viewModel.ManualPeerHint);
    }

    [Fact]
    public void A_peer_on_the_current_discovery_port_shows_no_hint_even_when_it_was_the_old_message_port()
    {
        var settings = new AppSettings { UserName = "Ada", DiscoveryPort = 2426, ManualPeers = ["10.0.0.9:2426"] };
        var viewModel = new SettingsViewModel(new HintChat(settings), settings);

        Assert.False(viewModel.HasManualPeerHint);
    }

    [Fact]
    public void The_hint_follows_changes_to_the_peers_and_both_ports()
    {
        var viewModel = CreateViewModel(manualPeers: "");
        Assert.False(viewModel.HasManualPeerHint);

        viewModel.ManualPeers = "10.0.0.9:24701";
        Assert.True(viewModel.HasManualPeerHint);

        viewModel.ManualPeers = "10.0.0.9";
        Assert.False(viewModel.HasManualPeerHint);

        viewModel.HubPort = 2500;
        viewModel.ManualPeers = "10.0.0.9:2500";
        Assert.True(viewModel.HasManualPeerHint);

        viewModel.DiscoveryPort = 2500;
        Assert.False(viewModel.HasManualPeerHint);

        viewModel.ManualPeers = "10.0.0.9:2426";
        Assert.True(viewModel.HasManualPeerHint);

        viewModel.HubPort = 2600;
        viewModel.DiscoveryPort = 2426;
        Assert.False(viewModel.HasManualPeerHint);

        var changed = new List<string>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");
        viewModel.ManualPeers = "10.0.0.9:2600";
        Assert.Contains(nameof(SettingsViewModel.HasManualPeerHint), changed);
        Assert.Contains(nameof(SettingsViewModel.ManualPeerHint), changed);
    }

    [Fact]
    public async Task Saving_with_the_hint_visible_succeeds_and_keeps_the_entry()
    {
        var settings = new AppSettings { UserName = "Ada", ManualPeers = ["10.0.0.9:24701"] };
        var chat = new HintChat(settings);
        var viewModel = new SettingsViewModel(chat, settings);
        Assert.True(viewModel.HasManualPeerHint);

        Assert.True(await viewModel.SaveAsync());

        Assert.NotNull(chat.Saved);
        Assert.Equal(["10.0.0.9:24701"], chat.Saved.ManualPeers);
        Assert.Equal("10.0.0.9:24701", viewModel.ManualPeers);
        Assert.False(viewModel.HasError);
    }

    [AvaloniaFact]
    public void The_hint_is_visible_in_the_window_and_save_stays_inside_it()
    {
        var settings = new AppSettings { UserName = "Ada", ManualPeers = ["10.0.0.9:24701"] };
        var window = new SettingsWindow(new HintChat(settings), settings);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var hint = window.FindControl<TextBlock>("ManualPeerHintText");
        Assert.NotNull(hint);
        Assert.True(hint.IsVisible);
        Assert.Contains("10.0.0.9:24701", hint.Text);
        Assert.Equal(TextWrapping.Wrap, hint.TextWrapping);

        var save = window.FindControl<Button>("SaveButton");
        Assert.NotNull(save);
        Assert.True(save.IsVisible);
        var topLeft = save.TranslatePoint(new Point(0, 0), window);
        Assert.NotNull(topLeft);
        Assert.True(topLeft.Value.Y >= 0, $"Save starts above the window: {topLeft.Value.Y}");
        Assert.True(topLeft.Value.Y + save.Bounds.Height <= window.ClientSize.Height,
            $"Save ({topLeft.Value.Y}+{save.Bounds.Height}) is below the window height {window.ClientSize.Height}");
        Assert.True(topLeft.Value.X + save.Bounds.Width <= window.ClientSize.Width,
            $"Save is wider than the window: {topLeft.Value.X}+{save.Bounds.Width}");

        window.Close();
    }

    [AvaloniaFact]
    public void The_hint_is_collapsed_in_the_window_without_suspicious_peers()
    {
        var settings = new AppSettings { UserName = "Ada", ManualPeers = ["10.0.0.9"] };
        var window = new SettingsWindow(new HintChat(settings), settings);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var hint = window.FindControl<TextBlock>("ManualPeerHintText");
        Assert.NotNull(hint);
        Assert.False(hint.IsVisible);

        window.Close();
    }

    [Fact]
    public async Task The_offer_lifetime_setting_offers_every_choice_and_saves_hours()
    {
        var settings = new AppSettings { UserName = "Ada" };
        var chat = new HintChat(settings);
        var viewModel = new SettingsViewModel(chat, settings);

        Assert.Equal(["1 hour", "24 hours", "7 days", "No limit"], viewModel.OfferLifetimeOptions);
        Assert.Equal("24 hours", viewModel.OfferLifetime);

        foreach (var (label, hours) in new[] { ("1 hour", 1), ("24 hours", 24), ("7 days", 168), ("No limit", 0) })
        {
            viewModel.OfferLifetime = label;
            Assert.True(await viewModel.SaveAsync());
            Assert.Equal(hours, chat.Saved!.OfferLifetimeHours);
            Assert.Equal(hours, chat.Saved.Clone().OfferLifetimeHours);
        }
    }

    private static SettingsViewModel CreateViewModel(string manualPeers)
    {
        var settings = new AppSettings { UserName = "Ada" };
        settings.ManualPeers = manualPeers
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        return new SettingsViewModel(new HintChat(settings), settings);
    }

    private sealed class HintChat(AppSettings settings) : IChatService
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
        public AppSettings? Saved { get; private set; }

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

        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
        {
            Saved = settings;
            return Task.CompletedTask;
        }

        public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode, CancellationToken ct = default) => Task.CompletedTask;
    }
}

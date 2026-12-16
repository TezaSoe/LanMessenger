using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LanMessenger.App.Services;
using LanMessenger.App.ViewModels;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Storage;
using Xunit;

namespace LanMessenger.App.Tests;

/// <summary>
/// A Send with files and text takes one time from the clock: the offer gets it, the text gets one
/// millisecond more, and the text is not held back while the files are hashed.
/// </summary>
public class SendTimingTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 3, 4, 5, 6, 7, 900, TimeSpan.Zero);

    [AvaloniaFact]
    public async Task One_send_gives_the_offer_its_time_and_the_text_one_millisecond_more()
    {
        var (viewModel, chat, file) = Create(Now);
        viewModel.PendingAttachments.Add(new AttachmentChip(file, isFolder: false));
        viewModel.ComposeText = "the report";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal([Now], chat.OfferTimes);
        Assert.Equal([Now.AddMilliseconds(1)], chat.TextTimes);
    }

    [AvaloniaFact]
    public async Task Text_sent_alone_keeps_the_send_time()
    {
        var (viewModel, chat, _) = Create(Now);
        viewModel.ComposeText = "just words";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Empty(chat.OfferTimes);
        Assert.Equal([Now], chat.TextTimes);
    }

    [AvaloniaFact]
    public async Task The_text_goes_out_while_the_files_are_still_being_hashed()
    {
        var (viewModel, chat, file) = Create(Now);
        chat.OfferGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PendingAttachments.Add(new AttachmentChip(file, isFolder: false));
        viewModel.ComposeText = "sending the big one";

        var send = viewModel.SendCommand.ExecuteAsync(null);

        // The offer is still blocked in its hash/send; the text must already have gone out.
        Assert.True(await WaitUntilAsync(() => chat.TextTimes.Count == 1));
        Assert.False(send.IsCompleted);

        chat.OfferGate.SetResult();
        await send;
        Assert.Equal([Now], chat.OfferTimes);
    }

    [AvaloniaFact]
    public async Task The_text_is_still_sent_when_the_offer_fails()
    {
        var (viewModel, chat, file) = Create(Now);
        chat.OfferFails = true;
        viewModel.PendingAttachments.Add(new AttachmentChip(file, isFolder: false));
        viewModel.ComposeText = "text survives";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Empty(chat.OfferTimes);
        Assert.Equal([Now.AddMilliseconds(1)], chat.TextTimes);
        Assert.Contains("File offer failed", viewModel.StatusText);
    }

    [AvaloniaFact]
    public void Files_that_arrive_after_the_text_still_show_before_it()
    {
        var (viewModel, chat, _) = Create(Now);
        var peer = viewModel.SelectedPeer!;

        chat.RaiseMessage(new ChatMessage
        {
            Id = Guid.NewGuid(), LocalNodeId = "self", PeerNodeId = peer.NodeId, PeerName = peer.Name,
            Text = "the text arrived first", IsIncoming = true,
            TimestampUtc = Now.AddMilliseconds(1)
        });
        chat.RaiseOffer(Offer(Now));

        var kinds = viewModel.Timeline.OfType<object>().ToList();
        var transferIndex = kinds.FindIndex(i => i is TransferViewModel);
        var messageIndex = kinds.FindIndex(i => i is MessageViewModel);
        Assert.True(transferIndex >= 0 && messageIndex >= 0);
        Assert.True(transferIndex < messageIndex, "the file card must sit above the text of the same send");
    }

    [AvaloniaFact]
    public void A_clock_hours_out_of_step_still_shows_the_files_first()
    {
        var (viewModel, chat, _) = Create(Now);
        var peer = viewModel.SelectedPeer!;
        var skewed = Now.AddHours(-5);

        chat.RaiseMessage(new ChatMessage
        {
            Id = Guid.NewGuid(), LocalNodeId = "self", PeerNodeId = peer.NodeId, PeerName = peer.Name,
            Text = "from the slow clock", IsIncoming = true,
            TimestampUtc = skewed.AddMilliseconds(1)
        });
        chat.RaiseOffer(Offer(skewed));

        var transfer = Assert.Single(viewModel.Timeline.OfType<TransferViewModel>());
        Assert.Equal(skewed.ToLocalTime(), transfer.Timestamp);
        Assert.True(viewModel.Timeline.IndexOf(transfer) <
            viewModel.Timeline.IndexOf(viewModel.Timeline.OfType<MessageViewModel>().Single()));
    }

    private static FileOfferDto Offer(DateTimeOffset created) => new()
    {
        TransferId = Guid.NewGuid(),
        FromNodeId = "peer",
        FromName = "Bob",
        Title = "report.pdf",
        Files = [new FileEntryDto("f1", "report.pdf", 10, "00", "token")],
        TotalBytes = 10,
        ExpiresUtc = created.AddMinutes(10),
        CreatedUtc = created
    };

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return true;
            await Task.Delay(10);
        }
        return condition();
    }

    private static (MainViewModel ViewModel, TimingChat Chat, string File) Create(DateTimeOffset now)
    {
        var directory = Path.Combine(Path.GetTempPath(), "lanmessenger-timing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "report.pdf");
        File.WriteAllBytes(file, new byte[32]);

        var settings = new AppSettings { UserName = "Ada" };
        var chat = new TimingChat(settings);
        var viewModel = new MainViewModel(chat, settings, clock: new FixedClock(now));
        chat.Announce();
        viewModel.SelectedPeer = viewModel.Peers.Single();
        return (viewModel, chat, file);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TimingChat(AppSettings settings) : IChatService
    {
        public event EventHandler<PeerChange>? PeerChanged;
#pragma warning disable CS0067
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
        public List<DateTimeOffset?> TextTimes { get; } = [];
        public List<DateTimeOffset?> OfferTimes { get; } = [];
        public TaskCompletionSource? OfferGate { get; set; }
        public bool OfferFails { get; set; }

        private static readonly PeerInfo Peer = new()
        {
            NodeId = "peer", UserName = "Bob", HostName = "bob-box", Os = "Linux",
            AppVersion = AppInfo.Version, HubPort = 24701
        };

        public void Announce()
        {
            Peers.Upsert(Peer);
            PeerChanged?.Invoke(this, new PeerChange(Peer, Removed: false, IsNew: true));
        }

        public void RaiseMessage(ChatMessage message) => MessageReceived?.Invoke(this, message);
        public void RaiseOffer(FileOfferDto offer) => FileOfferReceived?.Invoke(this, offer);

        public Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text,
            CancellationToken ct = default, DateTimeOffset? sentUtc = null)
        {
            TextTimes.Add(sentUtc);
            return Task.FromResult<IReadOnlyList<ChatMessage>>([]);
        }

        public async Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds,
            IEnumerable<string> paths, CancellationToken ct = default, DateTimeOffset? createdUtc = null,
            Action<string>? onMissingSource = null)
        {
            if (OfferGate is not null)
                await OfferGate.Task;
            if (OfferFails)
                throw new InvalidOperationException("peer refused the offer");
            OfferTimes.Add(createdUtc);
            return [];
        }

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);

        public Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TransferRecord>>([]);

        public bool IsTransferHeld(Guid transferId) => false;

        public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default) => Task.CompletedTask;
        public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public void CancelTransfer(Guid transferId) { }
        public Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode, CancellationToken ct = default) => Task.CompletedTask;
    }
}

using System.Collections.Concurrent;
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
using Xunit;

namespace LanMessenger.App.Tests;

public class TransferViewModelTests
{
    [AvaloniaFact]
    public void A_sent_transfer_is_labelled_You_and_carries_its_own_image_preview()
    {
        var folder = Directory.CreateTempSubdirectory("lanmessenger-preview");
        try
        {
            var image = Path.Combine(folder.FullName, "preview.png");
            File.WriteAllBytes(image, OnePixelPng);
            using var chat = new TestChat();
            var transfer = new TransferViewModel(chat, Guid.NewGuid(), "preview.png", "tayzarsoe", "node-b",
                incoming: false, DateTimeOffset.Now);

            // The sender's card is the outgoing one, so the progress feeds the local source path.
            transfer.SavedPath = image;

            Assert.Equal("You", transfer.Sender);
            Assert.True(WaitFor(() => transfer.Thumbnail is not null),
                "the sender's own image was not previewed");
            Assert.False(transfer.CanShowInFolder, "a sent transfer must not offer Show in folder");
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [AvaloniaFact]
    public void A_received_transfer_is_labelled_with_the_sender()
    {
        using var chat = new TestChat();
        var transfer = new TransferViewModel(chat, Guid.NewGuid(), "photo.jpg", "Alice", "node-a",
            incoming: true, DateTimeOffset.Now);

        Assert.Equal("Alice", transfer.Sender);
    }

    [AvaloniaFact]
    public void A_received_transfer_cancelled_by_the_sender_says_so_and_cannot_resume()
    {
        using var chat = new TestChat();
        var transfer = new TransferViewModel(chat, Guid.NewGuid(), "photo.jpg", "Alice", "node-a",
            incoming: true, DateTimeOffset.Now);

        transfer.State = "cancelledBySender";

        Assert.Equal("Cancelled by the sender", transfer.StateLabel);
        Assert.False(transfer.CanResume, "nothing can resume after the sender pulled the offer back");
        Assert.False(transfer.CanCancel);
    }

    [AvaloniaFact]
    public void An_undelivered_offer_says_so_and_offers_retry_until_it_arrives()
    {
        var chat = new StubChatService();
        var viewModel = new MainViewModel(chat, new AppSettings());
        var id = Guid.NewGuid();
        void Report(string state, string? error = null)
        {
            chat.ReportTransfer(new TransferProgress
            {
                TransferId = id,
                PeerName = "Alice",
                PeerNodeId = "node-a",
                IsIncoming = false,
                FileName = "report.txt",
                TotalBytes = 10,
                State = state,
                Error = error
            });
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        Report("undelivered", "Peer is offline.");
        var card = Assert.Single(viewModel.Transfers);
        Assert.Equal("Not delivered", card.StateLabel);
        Assert.Equal("Peer is offline.", card.Error);
        Assert.True(card.CanRetryOutgoing);

        Report("offered");
        Assert.Equal("Offered", card.StateLabel);
        Assert.False(card.CanRetryOutgoing);

        // After a failed download the receiver resumes; the sender has nothing to retry.
        Report("failed", "Disk full");
        Assert.False(card.CanRetryOutgoing);
    }

    [AvaloniaFact]
    public void A_cancel_names_who_cancelled_once_and_is_not_shown_as_an_error()
    {
        using var chat = new TestChat();
        TransferViewModel Card(bool incoming, string state, string error) =>
            new(chat, Guid.NewGuid(), "file.zip", "Alice", "node-a", incoming, DateTimeOffset.Now)
            {
                State = state,
                Error = error
            };

        var own = Card(incoming: false, "cancelled", "Cancelled by you");
        Assert.Equal("Cancelled", own.StateLabel);
        Assert.True(own.HasNotice);
        Assert.False(own.HasError);

        // The label says it already; the same words are not repeated below.
        var other = Card(incoming: true, "cancelledBySender", "Cancelled by the sender");
        Assert.Equal(other.Error, other.StateLabel);
        Assert.False(other.HasNotice);
        Assert.False(other.HasError);

        Assert.True(Card(incoming: true, "failed", "Disk full").HasError);
    }

    [AvaloniaFact]
    public void A_completed_file_kept_beside_another_can_be_shown_in_folder()
    {
        // "Keep both" saves "report (1).txt"; the card used to point at the folder, report the file
        // as missing and hide "Show in folder" for a file that was right there.
        var folder = Directory.CreateTempSubdirectory("lanmessenger-keepboth");
        try
        {
            var kept = Path.Combine(folder.FullName, "report (1).txt");
            File.WriteAllText(kept, "both");
            var launcher = new RecordingLauncher();
            using var chat = new TestChat();
            var transfer = new TransferViewModel(chat, Guid.NewGuid(), "report.txt", "Alice", "node-a",
                incoming: true, DateTimeOffset.Now, launcher)
            {
                State = "completed",
                SavedPath = kept
            };

            Assert.True(transfer.CanShowInFolder);
            Assert.False(transfer.SavedFileMissing);

            transfer.ShowSavedPathInFolderCommand.Execute(null);
            Assert.Equal(kept, launcher.Revealed);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [AvaloniaFact]
    public void A_completed_folder_transfer_can_be_shown_in_folder()
    {
        var folder = Directory.CreateTempSubdirectory("lanmessenger-folder");
        try
        {
            using var chat = new TestChat();
            var transfer = new TransferViewModel(chat, Guid.NewGuid(), "Photos", "Alice", "node-a",
                incoming: true, DateTimeOffset.Now)
            {
                State = "completed",
                SavedPath = folder.FullName
            };

            Assert.True(transfer.CanShowInFolder);
            Assert.False(transfer.SavedFileMissing);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static bool WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (condition())
                return true;
            Thread.Sleep(10);
        }
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return condition();
    }

    private static byte[] OnePixelPng => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private sealed class RecordingLauncher : IFileLauncher
    {
        public string? Revealed { get; private set; }
        public void ShowInFolder(string path) => Revealed = path;
    }

    /// <summary>A chat service that does nothing; these tests only build view models.</summary>
    private sealed class TestChat : IChatService, IDisposable
    {
#pragma warning disable CS0067
        public PeerInfo Self => new() { NodeId = "self", UserName = "Me", HostName = "host", AppVersion = "1" };
        public PeerRegistry Peers => null!;
        public AppSettings Settings => null!;
        public event EventHandler<PeerChange>? PeerChanged;
        public event EventHandler<ChatMessage>? MessageReceived;
        public event EventHandler<MessageStateChanged>? MessageStateChanged;
        public event EventHandler<FileOfferDto>? FileOfferReceived;
        public event EventHandler<TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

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

        public void Dispose() { }
    }

    [Fact]
    public void Accepting_an_offer_keeps_the_ui_thread_free_while_the_sender_is_contacted()
    {
        using var ui = new SingleThreadContext();
        using var chat = new SlowAcceptChat();
        var transfer = new TransferViewModel(chat, Guid.NewGuid(), "file.bin", "Alice", "node-a",
            incoming: true, DateTimeOffset.UnixEpoch);

        var commandReturned = new ManualResetEventSlim();
        Task? accept = null;
        ui.Post(_ =>
        {
            accept = transfer.AcceptCommand.ExecuteAsync(null);
            commandReturned.Set();
        });

        Assert.True(commandReturned.Wait(TimeSpan.FromSeconds(10)),
            "clicking Accept did not return to the UI thread while the sender was being contacted");
        Assert.True(chat.Entered.Wait(TimeSpan.FromSeconds(10)),
            "the chat service was never called");
        Assert.NotEqual(ui.ThreadId, chat.ThreadId);

        // The sender is still holding the call open; the UI thread must still serve other work.
        var pingServed = new ManualResetEventSlim();
        ui.Post(_ => pingServed.Set());
        Assert.True(pingServed.Wait(TimeSpan.FromSeconds(10)),
            "the UI thread was blocked while the sender was slow to answer");

        chat.Release();
        Assert.True(accept!.Wait(TimeSpan.FromSeconds(10)), "the accept command never finished");
        Assert.Equal("downloading", transfer.State);
    }

    /// <summary>A single thread that runs posted work, standing in for the UI thread.</summary>
    private sealed class SingleThreadContext : IDisposable
    {
        private readonly BlockingCollection<SendOrPostCallback> _queue = new();
        private readonly Thread _thread;

        public SingleThreadContext()
        {
            _thread = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new QueueContext(_queue));
                foreach (var work in _queue.GetConsumingEnumerable())
                    work(null);
            })
            { IsBackground = true, Name = "test-ui" };
            _thread.Start();
        }

        public int ThreadId => _thread.ManagedThreadId;

        public void Post(SendOrPostCallback work) => _queue.Add(work);

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(10));
            _queue.Dispose();
        }

        private sealed class QueueContext(BlockingCollection<SendOrPostCallback> queue) : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object? state) => queue.Add(_ => d(state));
        }
    }

    /// <summary>Answers an offer only when released, the way an unreachable sender holds a connect open.</summary>
    private sealed class SlowAcceptChat : IChatService, IDisposable
    {
        private readonly ManualResetEventSlim _gate = new();

        public ManualResetEventSlim Entered { get; } = new();
        public int ThreadId { get; private set; }

        public void Release() => _gate.Set();

        public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default)
        {
            Entered.Set();
            ThreadId = Environment.CurrentManagedThreadId;
            _gate.Wait(TimeSpan.FromSeconds(30), ct);
            return Task.CompletedTask;
        }

        public void Dispose() => _gate.Set();

#pragma warning disable CS0067 // the interface requires these events; no test raises them
        public PeerInfo Self => null!;
        public PeerRegistry Peers => null!;
        public AppSettings Settings => null!;

        public event EventHandler<PeerChange>? PeerChanged;
        public event EventHandler<ChatMessage>? MessageReceived;
        public event EventHandler<MessageStateChanged>? MessageStateChanged;
        public event EventHandler<FileOfferDto>? FileOfferReceived;
        public event EventHandler<TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

        public Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text,
            CancellationToken ct = default, DateTimeOffset? sentUtc = null) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>([]);

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>([]);

        public Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TransferRecord>>([]);

        public bool IsTransferHeld(Guid transferId) => false;

        public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds,
            IEnumerable<string> paths, CancellationToken ct = default, DateTimeOffset? createdUtc = null,
            Action<string>? onMissingSource = null) =>
            Task.FromResult<IReadOnlyList<FileOfferDto>>([]);

        public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public void CancelTransfer(Guid transferId) { }
        public Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode, CancellationToken ct = default) => Task.CompletedTask;
    }
}

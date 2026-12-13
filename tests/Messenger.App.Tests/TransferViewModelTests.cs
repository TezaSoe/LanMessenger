using System.Collections.Concurrent;
using Messenger.App.ViewModels;
using Messenger.Core;
using Messenger.Core.Hosting;
using Messenger.Core.Hubs;
using Messenger.Core.Models;
using Messenger.Core.Peers;
using Messenger.Core.Storage;
using Xunit;

namespace Messenger.App.Tests;

public class TransferViewModelTests
{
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
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>([]);

        public Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TransferRecord>>([]);

        public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds,
            IEnumerable<string> paths, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FileOfferDto>>([]);

        public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public void CancelTransfer(Guid transferId) { }
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }
}

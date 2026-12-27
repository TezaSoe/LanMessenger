using System.Collections.Concurrent;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Transfers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.Core.Tests;

public class TimeDependentTests
{
    [Fact]
    public async Task Heartbeat_is_sent_only_when_the_clock_advances()
    {
        await using var cluster = new TestCluster();
        var senderClock = new FakeTimeProvider();
        var receiverClock = new FakeTimeProvider();

        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: senderClock, heartbeatInterval: TimeSpan.FromHours(1));
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: receiverClock, heartbeatInterval: TimeSpan.FromHours(1));

        var seen = 0;
        b.Discovery.PeerSeen += (_, peer) =>
        {
            if (peer.NodeId == a.Self.NodeId)
                Interlocked.Increment(ref seen);
        };
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(a.Self.NodeId) is not null));

        // a had no unicast target when it started, so point its heartbeats at b now.
        a.Options.UnicastTargets.Add($"127.0.0.1:{b.Options.DiscoveryPort}");
        var before = Volatile.Read(ref seen);

        senderClock.Advance(TimeSpan.FromHours(1));

        Assert.True(await TestCluster.WaitUntilAsync(() => Volatile.Read(ref seen) > before));
    }

    [Fact]
    public async Task Peers_expire_when_the_clock_passes_the_timeout()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));

        // Moves on until it happens: a greeting still on its way counts as a new sign of life.
        Assert.True(await TestCluster.WaitUntilAsync(() =>
        {
            clock.Advance(a.Options.PeerTimeout);
            return a.Peers.Find(b.Self.NodeId) is null && b.Peers.Find(a.Self.NodeId) is null;
        }));
    }

    [Fact]
    public async Task Outbox_retry_runs_on_the_injected_clock()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var store = new CountingStore(new EfMessageStore(new TestContextFactory(Path.Combine(cluster.Root, "Alice"))));
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1), messageStore: store);

        a.Peers.Upsert(new PeerInfo
        {
            NodeId = "offline-peer",
            UserName = "Offline",
            HostName = "nowhere",
            HubPort = 1,
            Addresses = ["127.0.0.1"],
            LastSeenUtc = clock.GetUtcNow()
        });

        var sent = Assert.Single(await a.Messaging.SendTextAsync(["offline-peer"], "are you there?"));
        Assert.Equal(MessageState.Pending, sent.State);
        await a.Messaging.RetryPendingAsync();
        var before = store.PendingFetches;

        clock.Advance(a.Options.OutboxRetryInterval);

        Assert.True(await TestCluster.WaitUntilAsync(() => store.PendingFetches > before));
        Assert.Equal(MessageState.Pending, Assert.Single(await a.Messaging.GetConversationAsync("offline-peer")).State);
    }

    [Fact]
    public async Task Offer_lapses_when_the_clock_passes_its_lifetime()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(a.Self.NodeId) is not null));

        var source = Path.Combine(cluster.Root, "src", "expiring.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source, "expires with the offer");

        var offers = new ConcurrentQueue<FileOfferDto>();
        b.Transfers.OfferReceived += (_, offer) => offers.Enqueue(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        Assert.True(await TestCluster.WaitUntilAsync(() => !offers.IsEmpty));
        var offer = offers.Single();

        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId && progress.State == "failed")
                failed.TrySetResult();
        };

        clock.Advance(a.Options.OfferLifetime + TimeSpan.FromMinutes(1));

        Assert.Equal(TransferStartOutcome.OfferGone, await b.Transfers.AcceptAsync(offer.TransferId));
        Assert.False(File.Exists(Path.Combine(b.Options.DownloadDirectory, "Alice", offer.Title)));
    }

    [Fact]
    public async Task Offer_lifetime_is_counted_from_the_receivers_own_clock()
    {
        await using var cluster = new TestCluster();
        var senderClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var receiverClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: senderClock, heartbeatInterval: TimeSpan.FromHours(1));
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: receiverClock, heartbeatInterval: TimeSpan.FromHours(1));
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(a.Self.NodeId) is not null));
        a.Options.OfferLifetime = TimeSpan.FromHours(1);

        var source = Path.Combine(cluster.Root, "src", "clock-skew.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source, "counted locally");
        var offers = new ConcurrentQueue<FileOfferDto>();
        b.Transfers.OfferReceived += (_, offer) => offers.Enqueue(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        Assert.True(await TestCluster.WaitUntilAsync(() => !offers.IsEmpty));
        var offer = offers.Single();
        Assert.Equal(3600, offer.LifetimeSeconds);

        // The sender clock is a day ahead, but the receiver counts one hour from when it received it.
        receiverClock.Advance(TimeSpan.FromMinutes(61));
        b.Peers.Upsert(new PeerInfo
        {
            NodeId = a.Self.NodeId,
            UserName = "Alice",
            HostName = "box",
            HubPort = a.Options.HubPort,
            Addresses = ["127.0.0.1"],
            LastSeenUtc = receiverClock.GetUtcNow()
        });
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).SingleOrDefault(r => r.Id == offer.TransferId)?.State == TransferStates.Expired));
        Assert.Equal(TransferStartOutcome.OfferGone, await b.Transfers.AcceptAsync(offer.TransferId));
    }

    [Fact]
    public async Task No_limit_keeps_an_offer_open_forever()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(a.Self.NodeId) is not null));
        a.Options.OfferLifetime = Timeout.InfiniteTimeSpan;

        var source = Path.Combine(cluster.Root, "src", "forever.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source, "never expires");
        var offers = new ConcurrentQueue<FileOfferDto>();
        b.Transfers.OfferReceived += (_, offer) => offers.Enqueue(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        Assert.True(await TestCluster.WaitUntilAsync(() => !offers.IsEmpty));
        var offer = offers.Single();
        Assert.Equal(0, offer.LifetimeSeconds);

        clock.Advance(TimeSpan.FromHours(25));
        b.Peers.Upsert(new PeerInfo
        {
            NodeId = a.Self.NodeId,
            UserName = "Alice",
            HostName = "box",
            HubPort = a.Options.HubPort,
            Addresses = ["127.0.0.1"],
            LastSeenUtc = clock.GetUtcNow()
        });
        a.Peers.Upsert(new PeerInfo
        {
            NodeId = b.Self.NodeId,
            UserName = "Bob",
            HostName = "box",
            HubPort = b.Options.HubPort,
            Addresses = ["127.0.0.1"],
            LastSeenUtc = clock.GetUtcNow()
        });
        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
    }

    [Fact]
    public async Task A_lapsed_offer_is_saved_as_expired_on_both_sides_without_an_error()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(a.Self.NodeId) is not null));

        var source = Path.Combine(cluster.Root, "src", "lapsed.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source, "nobody answered");

        var offers = new ConcurrentQueue<FileOfferDto>();
        b.Transfers.OfferReceived += (_, offer) => offers.Enqueue(offer);
        var senderStates = new ConcurrentQueue<string>();
        a.Transfers.ProgressChanged += (_, progress) => senderStates.Enqueue(progress.State);
        var receiverStates = new ConcurrentQueue<string>();
        b.Transfers.ProgressChanged += (_, progress) => receiverStates.Enqueue(progress.State);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        Assert.True(await TestCluster.WaitUntilAsync(() => !offers.IsEmpty));
        var offer = offers.Single();

        clock.Advance(a.Options.OfferLifetime + TimeSpan.FromMinutes(1));

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await a.GetTransfersAsync(b.Self.NodeId)).SingleOrDefault()?.State == TransferStates.Expired &&
            (await b.GetTransfersAsync(a.Self.NodeId)).SingleOrDefault()?.State == TransferStates.Expired));
        Assert.Contains(TransferStates.Expired, senderStates);
        Assert.Contains(TransferStates.Expired, receiverStates);
        Assert.DoesNotContain("failed", senderStates);
        Assert.DoesNotContain("failed", receiverStates);
    }

    [Fact]
    public async Task Only_an_unanswered_offer_expires()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(b.Self.NodeId) is not null));

        var source = Path.Combine(cluster.Root, "src", "answered.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source, "answered or not");

        var states = new ConcurrentQueue<(Guid Id, string State)>();
        a.Transfers.ProgressChanged += (_, progress) => states.Enqueue((progress.TransferId, progress.State));
        var bob = a.Peers.Find(b.Self.NodeId)!;
        var declined = (await a.Transfers.SendFilesAsync(bob, [source]))!.TransferId;
        var accepted = (await a.Transfers.SendFilesAsync(bob, [source]))!.TransferId;
        var unanswered = (await a.Transfers.SendFilesAsync(bob, [source]))!.TransferId;
        // The answers alone: the accepted download is still running when the lifetime passes.
        a.Events.RaiseAnswer(new FileOfferResponse(declined, b.Self.NodeId, false));
        a.Events.RaiseAnswer(new FileOfferResponse(accepted, b.Self.NodeId, true));

        clock.Advance(a.Options.OfferLifetime + TimeSpan.FromMinutes(1));

        async Task<string?> SavedStateAsync(Guid id) =>
            (await a.GetTransfersAsync(b.Self.NodeId)).SingleOrDefault(t => t.Id == id)?.State;
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            await SavedStateAsync(unanswered) == TransferStates.Expired));
        Assert.Equal(TransferStates.Declined, await SavedStateAsync(declined));
        Assert.Equal(TransferStates.Accepted, await SavedStateAsync(accepted));
        Assert.DoesNotContain((declined, TransferStates.Expired), states);
        Assert.DoesNotContain((accepted, TransferStates.Expired), states);

        a.Events.RaiseTransferStatus(new TransferStatus
        {
            TransferId = accepted,
            FromNodeId = b.Self.NodeId,
            State = TransferStates.Completed,
            FileName = "answered.txt"
        });
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            await SavedStateAsync(accepted) == TransferStates.Completed));
        Assert.Contains((accepted, TransferStates.Completed), states);
    }

    [Fact]
    public async Task A_late_receiver_cancel_does_not_rewrite_the_senders_own_cancel()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(b.Self.NodeId) is not null));

        var source = Path.Combine(cluster.Root, "src", "pulled-back.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source, "pulled back");
        var id = (await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]))!.TransferId;

        async Task<string?> SavedStateAsync() =>
            (await a.GetTransfersAsync(b.Self.NodeId)).SingleOrDefault(t => t.Id == id)?.State;
        await a.Transfers.CancelOutgoingAsync(id);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            await SavedStateAsync() == TransferStates.Cancelled));

        a.Events.RaiseTransferStatus(new TransferStatus
        {
            TransferId = id,
            FromNodeId = b.Self.NodeId,
            State = "cancelled",
            FileName = "pulled-back.txt"
        });

        // The report is handled in the background; give a wrong write the time to land.
        await Task.Delay(500);
        Assert.Equal(TransferStates.Cancelled, await SavedStateAsync());
    }

    [Fact]
    public async Task Retry_skips_a_message_that_is_still_being_delivered()
    {
        await using var cluster = new TestCluster();
        var bStore = new BlockingStore(new EfMessageStore(new TestContextFactory(Path.Combine(cluster.Root, "Bob"))));
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            messageStore: bStore);
        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(b.Self.NodeId) is not null));

        var delivered = 0;
        b.Messaging.MessageReceived += (_, _) => Interlocked.Increment(ref delivered);

        var sends = a.Messaging.SendTextAsync([b.Self.NodeId], "in flight");
        await bStore.FirstIncomingSave.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(sends.IsCompleted);

        // The outbox still lists the message as Pending while its first copy is on the wire;
        // retrying now must not put a second copy on the wire.
        await a.Messaging.RetryPendingAsync();
        Assert.Equal(1, bStore.IncomingSaves);

        bStore.Release();
        var sent = Assert.Single(await sends);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await a.Messaging.GetConversationAsync(b.Self.NodeId)).Single().State == MessageState.Delivered));

        Assert.Equal(1, bStore.IncomingSaves);
        Assert.Equal(1, Volatile.Read(ref delivered));
        var conversation = await b.Messaging.GetConversationAsync(a.Self.NodeId);
        Assert.Equal(sent.Id, Assert.Single(conversation).Id);
    }

    [Fact]
    public async Task Retry_ignores_a_pending_snapshot_taken_before_the_row_committed_sent()
    {
        await using var cluster = new TestCluster();
        var senderStore = new StalePendingStore(
            new EfMessageStore(new TestContextFactory(Path.Combine(cluster.Root, "Alice"))));
        var bStore = new BlockingStore(
            new EfMessageStore(new TestContextFactory(Path.Combine(cluster.Root, "Bob"))));
        bStore.Release(); // the first copy completes at once: this test is about the snapshot, not the wire

        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            messageStore: senderStore);
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            messageStore: bStore);
        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(b.Self.NodeId) is not null));

        var sent = Assert.Single(await a.Messaging.SendTextAsync([b.Self.NodeId], "one copy"));
        await TestCluster.WaitUntilAsync(async () => IsCommitted((await a.Messaging.GetConversationAsync(b.Self.NodeId)).Single().State));
        // Sent or later: the peer's read receipt may land before the poll, so only "committed" is stable.
        Assert.True(IsCommitted(Assert.Single(await a.Messaging.GetConversationAsync(b.Self.NodeId)).State));
        Assert.Equal(1, bStore.IncomingSaves);

        // The outbox keeps returning the snapshot it read before the row committed Sent. Delivering
        // from it would be a second copy of a message the peer already has.
        senderStore.Stale = sent with { State = MessageState.Pending };
        await a.Messaging.RetryPendingAsync();

        Assert.Equal(1, bStore.IncomingSaves);
        Assert.True(IsCommitted(Assert.Single(await a.Messaging.GetConversationAsync(b.Self.NodeId)).State));
    }

    private static bool IsCommitted(MessageState state) => state is MessageState.Sent or MessageState.Delivered;

    private sealed class CountingStore(IMessageStore inner) : IMessageStore
    {
        private int _pendingFetches;

        public int PendingFetches => Volatile.Read(ref _pendingFetches);

        public Task<bool> SaveMessageAsync(ChatMessage message, CancellationToken ct = default) =>
            inner.SaveMessageAsync(message, ct);

        public Task UpdateMessageStateAsync(Guid messageId, MessageState state, CancellationToken ct = default) =>
            inner.UpdateMessageStateAsync(messageId, state, ct);

        public Task<ChatMessage?> GetMessageAsync(Guid messageId, CancellationToken ct = default) =>
            inner.GetMessageAsync(messageId, ct);

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, int limit = 500, CancellationToken ct = default) =>
            inner.GetConversationAsync(peerNodeId, limit, ct);

        public Task<IReadOnlyList<ChatMessage>> GetRecentAsync(int limit = 200, CancellationToken ct = default) =>
            inner.GetRecentAsync(limit, ct);

        public Task<IReadOnlyList<ChatMessage>> GetPendingAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _pendingFetches);
            return inner.GetPendingAsync(ct);
        }

        public Task DeleteMessageAsync(Guid messageId, CancellationToken ct = default) =>
            inner.DeleteMessageAsync(messageId, ct);
    }

    /// <summary>Hands the outbox a fixed snapshot, whatever the stored row says.</summary>
    private sealed class StalePendingStore(IMessageStore inner) : IMessageStore
    {
        public ChatMessage? Stale { get; set; }

        public Task<IReadOnlyList<ChatMessage>> GetPendingAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>(Stale is { } stale ? [stale] : []);

        public Task<bool> SaveMessageAsync(ChatMessage message, CancellationToken ct = default) =>
            inner.SaveMessageAsync(message, ct);

        public Task UpdateMessageStateAsync(Guid messageId, MessageState state, CancellationToken ct = default) =>
            inner.UpdateMessageStateAsync(messageId, state, ct);

        public Task<ChatMessage?> GetMessageAsync(Guid messageId, CancellationToken ct = default) =>
            inner.GetMessageAsync(messageId, ct);

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, int limit = 500, CancellationToken ct = default) =>
            inner.GetConversationAsync(peerNodeId, limit, ct);

        public Task<IReadOnlyList<ChatMessage>> GetRecentAsync(int limit = 200, CancellationToken ct = default) =>
            inner.GetRecentAsync(limit, ct);

        public Task DeleteMessageAsync(Guid messageId, CancellationToken ct = default) =>
            inner.DeleteMessageAsync(messageId, ct);
    }

    private sealed class BlockingStore(IMessageStore inner) : IMessageStore
    {
        private readonly TaskCompletionSource _firstIncomingSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _incomingSaves;

        public Task FirstIncomingSave => _firstIncomingSave.Task;
        public int IncomingSaves => Volatile.Read(ref _incomingSaves);
        public void Release() => _release.TrySetResult();

        public async Task<bool> SaveMessageAsync(ChatMessage message, CancellationToken ct = default)
        {
            if (message.IsIncoming)
            {
                var count = Interlocked.Increment(ref _incomingSaves);
                if (count == 1)
                {
                    _firstIncomingSave.TrySetResult();
                    await _release.Task.WaitAsync(ct).ConfigureAwait(false);
                }
            }

            return await inner.SaveMessageAsync(message, ct).ConfigureAwait(false);
        }

        public Task UpdateMessageStateAsync(Guid messageId, MessageState state, CancellationToken ct = default) =>
            inner.UpdateMessageStateAsync(messageId, state, ct);

        public Task<ChatMessage?> GetMessageAsync(Guid messageId, CancellationToken ct = default) =>
            inner.GetMessageAsync(messageId, ct);

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, int limit = 500, CancellationToken ct = default) =>
            inner.GetConversationAsync(peerNodeId, limit, ct);

        public Task<IReadOnlyList<ChatMessage>> GetRecentAsync(int limit = 200, CancellationToken ct = default) =>
            inner.GetRecentAsync(limit, ct);

        public Task<IReadOnlyList<ChatMessage>> GetPendingAsync(CancellationToken ct = default) =>
            inner.GetPendingAsync(ct);

        public Task DeleteMessageAsync(Guid messageId, CancellationToken ct = default) =>
            inner.DeleteMessageAsync(messageId, ct);
    }

    private sealed class TestContextFactory(string dataDirectory) : IDbContextFactory<MessengerDbContext>
    {
        public MessengerDbContext CreateDbContext()
        {
            Directory.CreateDirectory(dataDirectory);
            var builder = new DbContextOptionsBuilder<MessengerDbContext>()
                .UseSqlite($"Data Source={Path.Combine(dataDirectory, LocalStoreNotice.FileName)}");
            return new MessengerDbContext(builder.Options);
        }

        public Task<MessengerDbContext> CreateDbContextAsync(CancellationToken ct = default) =>
            Task.FromResult(CreateDbContext());
    }
}

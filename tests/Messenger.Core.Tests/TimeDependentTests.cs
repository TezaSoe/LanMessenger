using System.Collections.Concurrent;
using Messenger.Core.Hubs;
using Messenger.Core.Models;
using Messenger.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Messenger.Core.Tests;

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

        clock.Advance(a.Options.PeerTimeout + TimeSpan.FromSeconds(1));

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is null && b.Peers.Find(a.Self.NodeId) is null));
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

        Assert.False(await b.Transfers.AcceptAsync(offer.TransferId));
        Assert.False(Directory.Exists(Path.Combine(b.Options.DownloadDirectory, "Alice", offer.Title)));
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

    private sealed class CountingStore(IMessageStore inner) : IMessageStore
    {
        private int _pendingFetches;

        public int PendingFetches => Volatile.Read(ref _pendingFetches);

        public Task<bool> SaveMessageAsync(ChatMessage message, CancellationToken ct = default) =>
            inner.SaveMessageAsync(message, ct);

        public Task UpdateMessageStateAsync(Guid messageId, MessageState state, CancellationToken ct = default) =>
            inner.UpdateMessageStateAsync(messageId, state, ct);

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
                .UseSqlite($"Data Source={Path.Combine(dataDirectory, "messages.db")}");
            return new MessengerDbContext(builder.Options);
        }

        public Task<MessengerDbContext> CreateDbContextAsync(CancellationToken ct = default) =>
            Task.FromResult(CreateDbContext());
    }
}

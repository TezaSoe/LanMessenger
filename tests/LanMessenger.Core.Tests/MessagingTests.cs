using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Time.Testing;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Security;
using Xunit;

namespace LanMessenger.Core.Tests;

public class MessagingTests
{
    /// <summary>A peer that refuses the handshake at once, like a host that is off — no socket, no waiting.</summary>
    private sealed class UnreachableConnection : IPeerConnection
    {
        public HubConnectionState State => HubConnectionState.Disconnected;
        public event EventHandler? Closed;

        public Task StartAsync(CancellationToken ct = default) =>
            throw new TimeoutException("peer is unreachable");

        public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) =>
            throw new InvalidOperationException("not connected");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// A node whose only peer never answers. The fake clock keeps the peer from expiring however long
    /// the delivery takes, so the test measures retry behaviour and not peer timeouts or socket latency.
    /// </summary>
    private static async Task<MessengerNode> AddNodeWithUnreachablePeerAsync(TestCluster cluster)
    {
        var clock = new FakeTimeProvider();
        var node = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), timeProvider: clock);
        node.Connections.ConnectFactory = _ => new UnreachableConnection();
        node.Peers.Upsert(new PeerInfo
        {
            NodeId = "offline-peer",
            UserName = "Offline",
            HostName = "nowhere",
            HubPort = 1,
            Addresses = ["127.0.0.1"],
            LastSeenUtc = clock.GetUtcNow()
        });
        return node;
    }

    [Fact]
    public async Task Both_sides_list_each_other_as_a_peer_with_history_after_a_message()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));
        Assert.Empty(await a.GetHistoryPeersAsync());

        await a.SendTextAsync([b.Self.NodeId], "hello");

        Assert.True(await TestCluster.WaitUntilAsync(async () => (await b.GetHistoryPeersAsync()).Count == 1));
        var bob = Assert.Single(await a.GetHistoryPeersAsync());
        Assert.Equal((b.Self.NodeId, "Bob"), (bob.NodeId, bob.Name));
        var alice = Assert.Single(await b.GetHistoryPeersAsync());
        Assert.Equal((a.Self.NodeId, "Alice"), (alice.NodeId, alice.Name));
    }

    [Fact]
    public async Task Message_is_delivered_acknowledged_and_persisted()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));

        var received = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Messaging.MessageReceived += (_, message) => received.TrySetResult(message);
        var delivered = new TaskCompletionSource<MessageStateChanged>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Messaging.MessageStateChanged += (_, change) =>
        {
            if (change.State == MessageState.Delivered)
                delivered.TrySetResult(change);
        };

        var sent = await a.Messaging.SendTextAsync([b.Self.NodeId], "hello over the LAN");
        var message = Assert.Single(sent);

        var incoming = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hello over the LAN", incoming.Text);
        Assert.Equal(a.Self.NodeId, incoming.PeerNodeId);
        Assert.True(incoming.IsIncoming);

        var ack = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(message.Id, ack.MessageId);

        var history = await b.Messaging.GetConversationAsync(a.Self.NodeId);
        Assert.Contains(history, m => m.Id == message.Id && m.Text == "hello over the LAN");
    }

    [Fact]
    public async Task Message_reaches_multiple_recipients_individually()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        var c = await cluster.AddNodeAsync("Carol", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Snapshot.Count == 2 && b.Peers.Find(a.Self.NodeId) is not null && c.Peers.Find(a.Self.NodeId) is not null));

        var bMessages = new ConcurrentBag<ChatMessage>();
        var cMessages = new ConcurrentBag<ChatMessage>();
        b.Messaging.MessageReceived += (_, m) => bMessages.Add(m);
        c.Messaging.MessageReceived += (_, m) => cMessages.Add(m);

        await a.Messaging.SendTextAsync([b.Self.NodeId, c.Self.NodeId], "broadcast-ish");

        Assert.True(await TestCluster.WaitUntilAsync(() => bMessages.Count == 1 && cMessages.Count == 1));
        Assert.Equal("broadcast-ish", bMessages.Single().Text);
        Assert.Equal("broadcast-ish", cMessages.Single().Text);
    }

    [Fact]
    public async Task Read_receipt_propagates_to_the_sender()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));

        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Messaging.MessageReceived += (_, _) => delivered.TrySetResult();
        var read = new TaskCompletionSource<MessageStateChanged>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Messaging.MessageStateChanged += (_, change) =>
        {
            if (change.State == MessageState.Read)
                read.TrySetResult(change);
        };

        var sent = Assert.Single(await a.Messaging.SendTextAsync([b.Self.NodeId], "read me"));
        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await b.Messaging.MarkIncomingReadAsync(a.Self.NodeId);
        var receipt = await read.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(sent.Id, receipt.MessageId);
    }

    [Fact]
    public async Task Offline_messages_are_queued_then_marked_failed_after_retries()
    {
        await using var cluster = new TestCluster();
        var a = await AddNodeWithUnreachablePeerAsync(cluster);

        var sent = Assert.Single(await a.Messaging.SendTextAsync(["offline-peer"], "are you there?"));
        Assert.Equal(MessageState.Pending, sent.State);

        for (var i = 0; i < 5; i++)
            await a.Messaging.RetryPendingAsync();

        var history = await a.Messaging.GetConversationAsync("offline-peer");
        Assert.Equal(MessageState.Failed, history.Single().State);
    }

    [Fact]
    public async Task Retrying_one_message_targets_only_that_message()
    {
        await using var cluster = new TestCluster();
        var a = await AddNodeWithUnreachablePeerAsync(cluster);

        var first = Assert.Single(await a.Messaging.SendTextAsync(["offline-peer"], "first"));
        var second = Assert.Single(await a.Messaging.SendTextAsync(["offline-peer"], "second"));

        Assert.True(await a.Messaging.RetryMessageAsync(first.Id));
        Assert.False(await a.Messaging.RetryMessageAsync(Guid.NewGuid()));

        var history = await a.Messaging.GetConversationAsync("offline-peer");
        Assert.Equal(2, history.Count);
        Assert.All(history, m => Assert.Contains(m.Id, new[] { first.Id, second.Id }));
        Assert.Equal(MessageState.Pending, history.Single(m => m.Id == second.Id).State);
    }

    /// <summary>Opens a hub connection the way a peer with the given clock would (see HubConnectionPool.Build).</summary>
    private static async Task<HubConnection> ConnectToHubAsync(MessengerNode node, string peerNodeId, long timestamp,
        string? lanKey)
    {
        var sig = Uri.EscapeDataString(new LanKeyAuthenticator(lanKey).BuildConnectionSignature(peerNodeId, timestamp));
        var connection = new HubConnectionBuilder()
            .WithUrl($"http://127.0.0.1:{node.Options.HubPort}/hub" +
                     $"?nodeId={Uri.EscapeDataString(peerNodeId)}&ts={timestamp}&sig={sig}")
            .Build();
        await connection.StartAsync().WaitAsync(TimeSpan.FromSeconds(10));
        return connection;
    }

    private static PeerInfo UnknownPeer(string nodeId) => new()
    {
        NodeId = nodeId,
        UserName = nodeId,
        HostName = "host",
        HubPort = 2426,
        Addresses = ["127.0.0.1"],
        LastSeenUtc = DateTimeOffset.UtcNow
    };

    /// <summary>A connection the hub answers and then closes, as it does when it rejects a peer.</summary>
    private sealed class ClosesAfterHandshakeConnection : IPeerConnection
    {
        public HubConnectionState State => HubConnectionState.Disconnected;
        public event EventHandler? Closed;

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) =>
            throw new InvalidOperationException("The 'InvokeCoreAsync' method cannot be called if the connection is not active");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_message_rejected_for_clock_skew_says_so_on_the_failed_message()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var node = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, lanKey: "s3cret");
        node.Connections.ConnectFactory = _ => new ClosesAfterHandshakeConnection();
        node.Peers.Upsert(new PeerInfo
        {
            NodeId = "skewed-peer",
            UserName = "Skewed",
            HostName = "windows-pc",
            HubPort = 2426,
            Addresses = ["127.0.0.1"],
            LastSeenUtc = clock.GetUtcNow(),
            ClockSkewSeconds = -3 * 86400
        });
        var changes = new ConcurrentQueue<MessageStateChanged>();
        node.Messaging.MessageStateChanged += (_, change) => changes.Enqueue(change);

        var sent = Assert.Single(await node.Messaging.SendTextAsync(["skewed-peer"], "hello?"));
        for (var i = 0; i < 5; i++)
            await node.Messaging.RetryPendingAsync();

        var failed = Assert.Single(changes, change => change.MessageId == sent.Id && change.State == MessageState.Failed);
        Assert.Equal("Peer rejected: clocks differ by 3 days", failed.Reason);
    }

    [Fact]
    public async Task An_offline_peer_is_not_reported_as_a_clock_skew_rejection()
    {
        await using var cluster = new TestCluster();
        var a = await AddNodeWithUnreachablePeerAsync(cluster);
        var changes = new ConcurrentQueue<MessageStateChanged>();
        a.Messaging.MessageStateChanged += (_, change) => changes.Enqueue(change);

        var sent = Assert.Single(await a.Messaging.SendTextAsync(["offline-peer"], "are you there?"));
        for (var i = 0; i < 5; i++)
            await a.Messaging.RetryPendingAsync();

        var failed = Assert.Single(changes, change => change.MessageId == sent.Id && change.State == MessageState.Failed);
        Assert.Null(failed.Reason);
    }

    [Fact]
    public async Task Hub_accepts_a_peer_whose_clock_is_days_off_when_no_LAN_key_is_set()
    {
        await using var cluster = new TestCluster();
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        b.Peers.Upsert(UnknownPeer("Windows-PC"));

        var threeDaysBehind = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3 * 86400;
        await using var connection = await ConnectToHubAsync(b, "Windows-PC", threeDaysBehind, lanKey: null);

        // The handshake alone proves nothing: a rejected peer is closed a few milliseconds later.
        await Task.Delay(300);
        Assert.Equal(HubConnectionState.Connected, connection.State);
    }

    [Fact]
    public async Task Hub_rejects_a_peer_whose_clock_is_days_off_when_a_LAN_key_is_set()
    {
        await using var cluster = new TestCluster();
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            lanKey: "s3cret");
        b.Peers.Upsert(UnknownPeer("Fresh-PC"));
        b.Peers.Upsert(UnknownPeer("Skewed-PC"));
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // Control: a current timestamp and a valid signature connect, so only the skew can be the cause.
        await using (var fresh = await ConnectToHubAsync(b, "Fresh-PC", now, "s3cret"))
        {
            await Task.Delay(300);
            Assert.Equal(HubConnectionState.Connected, fresh.State);
        }

        await using var skewed = await ConnectToHubAsync(b, "Skewed-PC", now - 3 * 86400, "s3cret");
        Assert.True(await TestCluster.WaitUntilAsync(
            () => skewed.State != HubConnectionState.Connected, timeoutMs: 5000),
            "the hub must close a connection whose clock is 3 days off when a LAN key is set");
    }
}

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

    [Fact]
    public async Task An_offline_peer_is_not_reported_as_a_refusal()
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
}

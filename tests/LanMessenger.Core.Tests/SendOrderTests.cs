using LanMessenger.Core;
using LanMessenger.Core.Discovery;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.Core.Tests;

/// <summary>
/// A Send takes one time: the files carry it, the text sits one millisecond after them. Arrival order
/// must not matter, and both sides must keep the same order after a restart.
/// </summary>
public class SendOrderTests
{
    private static readonly DateTimeOffset SendTime =
        new(2026, 2, 3, 4, 5, 6, 789, TimeSpan.Zero);

    private static async Task<string> CreateFileAsync(string path, int bytes = 1024)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, new byte[bytes]);
        return path;
    }

    private static async Task<(TestCluster Cluster, MessengerNode A, MessengerNode B)> PairAsync(
        TimeProvider? clockA = null, TimeProvider? clockB = null)
    {
        var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clockA);
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clockB);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));
        return (cluster, a, b);
    }

    [Fact]
    public async Task Files_and_text_of_one_send_keep_their_order_on_both_sides()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = await CreateFileAsync(Path.Combine(cluster.Root, "src", "report.pdf"));

        await a.SendFilesAsync([b.Self.NodeId], [source], createdUtc: SendTime);
        var text = await a.SendTextAsync([b.Self.NodeId], "here it is", sentUtc: SendTime.AddMilliseconds(1));

        Assert.Equal(SendTime.AddMilliseconds(1), Assert.Single(text).TimestampUtc);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetConversationAsync(a.Self.NodeId)).Any(m => m.Text == "here it is")));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).Any(t => t.TimestampUnixMs == SendTime.ToUnixTimeMilliseconds()) &&
            (await a.GetTransfersAsync(b.Self.NodeId)).Count == 1));

        foreach (var node in new[] { a, b })
        {
            var transfer = Assert.Single(await node.GetTransfersAsync(node == a ? b.Self.NodeId : a.Self.NodeId));
            var message = Assert.Single(await node.GetConversationAsync(node == a ? b.Self.NodeId : a.Self.NodeId));
            Assert.Equal(SendTime.ToUnixTimeMilliseconds(), transfer.TimestampUnixMs);
            Assert.Equal(SendTime.AddMilliseconds(1), message.TimestampUtc);
            Assert.True(transfer.TimestampUnixMs < message.TimestampUtc.ToUnixTimeMilliseconds(),
                "the file must sort before the text of the same send");
        }
    }

    [Fact]
    public async Task Text_that_arrives_before_the_offer_still_sorts_after_it()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = await CreateFileAsync(Path.Combine(cluster.Root, "src", "late.bin"));

        await a.SendTextAsync([b.Self.NodeId], "the file follows", sentUtc: SendTime.AddMilliseconds(1));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetConversationAsync(a.Self.NodeId)).Any(m => m.Text == "the file follows")));

        await Task.Delay(150);
        await a.SendFilesAsync([b.Self.NodeId], [source], createdUtc: SendTime);

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).Count == 1));

        var transfer = Assert.Single(await b.GetTransfersAsync(a.Self.NodeId));
        var message = Assert.Single(await b.GetConversationAsync(a.Self.NodeId));
        Assert.Equal(SendTime.ToUnixTimeMilliseconds(), transfer.TimestampUnixMs);
        Assert.True(transfer.TimestampUnixMs < message.TimestampUtc.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task Clocks_hours_apart_keep_the_sender_time_on_both_sides()
    {
        var ahead = new FakeTimeProvider(SendTime.AddHours(3)) { AutoAdvanceAmount = TimeSpan.Zero };
        var (cluster, a, b) = await PairAsync(clockA: ahead);
        await using var _ = cluster;
        var source = await CreateFileAsync(Path.Combine(cluster.Root, "src", "skewed.txt"));

        var senderTime = ahead.GetUtcNow();
        await a.SendFilesAsync([b.Self.NodeId], [source], createdUtc: senderTime);
        await a.SendTextAsync([b.Self.NodeId], "clock skew", sentUtc: senderTime.AddMilliseconds(1));

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).Count == 1 &&
            (await b.GetConversationAsync(a.Self.NodeId)).Count == 1));

        var received = Assert.Single(await b.GetTransfersAsync(a.Self.NodeId));
        var message = Assert.Single(await b.GetConversationAsync(a.Self.NodeId));
        Assert.Equal(senderTime.ToUnixTimeMilliseconds(), received.TimestampUnixMs);
        Assert.Equal(senderTime.AddMilliseconds(1), message.TimestampUtc);
    }

    [Fact]
    public async Task Several_recipients_get_the_same_two_times()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        var c = await cluster.AddNodeAsync("Cara", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && a.Peers.Find(c.Self.NodeId) is not null &&
            b.Peers.Find(a.Self.NodeId) is not null && c.Peers.Find(a.Self.NodeId) is not null));
        var source = await CreateFileAsync(Path.Combine(cluster.Root, "src", "both.txt"));

        await a.SendFilesAsync([b.Self.NodeId, c.Self.NodeId], [source], createdUtc: SendTime);
        await a.SendTextAsync([b.Self.NodeId, c.Self.NodeId], "to both", sentUtc: SendTime.AddMilliseconds(1));

        foreach (var node in new[] { b, c })
        {
            Assert.True(await TestCluster.WaitUntilAsync(async () =>
                (await node.GetTransfersAsync(a.Self.NodeId)).Count == 1 &&
                (await node.GetConversationAsync(a.Self.NodeId)).Count == 1));
            Assert.Equal(SendTime.ToUnixTimeMilliseconds(),
                Assert.Single(await node.GetTransfersAsync(a.Self.NodeId)).TimestampUnixMs);
            Assert.Equal(SendTime.AddMilliseconds(1),
                Assert.Single(await node.GetConversationAsync(a.Self.NodeId)).TimestampUtc);
        }
    }

    [Fact]
    public async Task An_offer_without_a_created_time_is_ordered_by_the_receive_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 6, 7, 8, 9, 111, TimeSpan.Zero));
        var (cluster, a, b) = await PairAsync(clockB: clock);
        await using var _ = cluster;

        // An older peer sends no CreatedUtc; the receiver then uses its own clock.
        b.Events.RaiseOffer(new FileOfferDto
        {
            TransferId = Guid.NewGuid(),
            FromNodeId = a.Self.NodeId,
            FromName = "Alice",
            Title = "old.bin",
            Files = [new FileEntryDto("f1", "old.bin", 4, "00", "token")],
            TotalBytes = 4,
            ExpiresUtc = clock.GetUtcNow().AddMinutes(10)
        });

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).Count == 1));
        var record = Assert.Single(await b.GetTransfersAsync(a.Self.NodeId));
        Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds(), record.TimestampUnixMs);
    }

    [Fact]
    public async Task Order_after_a_restart_matches_the_live_timeline()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var bPorts = (Hub: TestCluster.NextHubPort(), Discovery: TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", bPorts.Hub, bPorts.Discovery, [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));

        var bobDirectory = b.Options.DataDirectory;
        var source = await CreateFileAsync(Path.Combine(cluster.Root, "src", "kept.txt"));

        await b.SendTextAsync([a.Self.NodeId], "text after files", sentUtc: SendTime.AddMilliseconds(1));
        await b.SendFilesAsync([a.Self.NodeId], [source], createdUtc: SendTime);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).Count == 1));
        await b.DisposeAsync();

        var reopened = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), dataDir: bobDirectory);
        var transfer = Assert.Single(await reopened.GetTransfersAsync(a.Self.NodeId));
        var message = Assert.Single(await reopened.GetConversationAsync(a.Self.NodeId));
        Assert.Equal(SendTime.ToUnixTimeMilliseconds(), transfer.TimestampUnixMs);
        Assert.Equal(SendTime.AddMilliseconds(1), message.TimestampUtc);
    }

    [Fact]
    public async Task A_recheck_sends_the_hello_to_the_discovery_port_not_the_hub_port()
    {
        var (cluster, a, _) = await PairAsync();
        await using var _ = cluster;
        var peer = a.Peers.Snapshot.First(p => p.NodeId != a.Self.NodeId);

        var target = UdpDiscoveryService.ReCheckTarget(peer, a.Options);

        Assert.NotNull(target);
        Assert.Equal(a.Options.DiscoveryPort, target.Port);
        Assert.NotEqual(peer.HubPort, target.Port);
        Assert.Equal(peer.PrimaryAddress, target.Address.ToString());
    }
}

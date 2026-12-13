using Messenger.Core.Hosting;
using Messenger.Core.Models;
using Xunit;

namespace Messenger.Core.Tests;

public class DiscoveryTests
{
    [Fact]
    public async Task Two_nodes_find_each_other_then_lose_the_peer_on_shutdown()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));

        var peer = a.Peers.Find(b.Self.NodeId)!;
        Assert.Equal("Bob", peer.UserName);
        Assert.Equal(b.Options.HubPort, peer.HubPort);
        Assert.Contains("127.0.0.1", peer.Addresses);

        await b.DisposeAsync();

        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(b.Self.NodeId) is null, 6000));
    }

    [Fact]
    public async Task Nodes_with_different_lan_keys_do_not_discover_each_other()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), lanKey: "key-a");
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a], lanKey: "key-b");

        // Control nodes on each side prove both discovery loops and both receiving sockets are live
        // while b's announcements reach a and are rejected, so the negative assertion below cannot
        // pass just because nothing was sent or nothing arrived.
        var aPeer = await cluster.AddNodeAsync("Carol", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a], lanKey: "key-a");
        var bPeer = await cluster.AddNodeAsync("Dave", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [b], lanKey: "key-b");

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(aPeer.Self.NodeId) is not null && b.Peers.Find(bPeer.Self.NodeId) is not null));

        Assert.Null(a.Peers.Find(b.Self.NodeId));
        Assert.DoesNotContain(b.Self.NodeId, a.Peers.Snapshot.Select(p => p.NodeId));
        Assert.Null(b.Peers.Find(a.Self.NodeId));
    }

    [Fact]
    public async Task Nodes_with_the_same_lan_key_discover_each_other()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), lanKey: "shared");
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a], lanKey: "shared");

        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(b.Self.NodeId) is not null));
    }

    [Fact]
    public async Task Peers_in_other_groups_are_ignored()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var options = new MessengerOptions
        {
            UserName = "Grouped",
            GroupName = "OtherGroup",
            HubPort = TestCluster.NextHubPort(),
            DiscoveryPort = TestCluster.NextDiscoveryPort(),
            DataDirectory = Path.Combine(cluster.Root, "grouped"),
            DownloadDirectory = Path.Combine(cluster.Root, "grouped", "Downloads"),
            EnableBroadcast = false
        };
        options.UnicastTargets.Add($"127.0.0.1:{a.Options.DiscoveryPort}");
        var b = await MessengerNode.CreateAsync(options);

        // A peer in a's own group proves a's discovery loop is running, so the absence of the
        // other-group peer is a rejection rather than a silent timeout.
        var sameGroup = await cluster.AddNodeAsync("SameGroup", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(sameGroup.Self.NodeId) is not null));

        Assert.Null(a.Peers.Find(b.Self.NodeId));
        await b.DisposeAsync();
    }
}

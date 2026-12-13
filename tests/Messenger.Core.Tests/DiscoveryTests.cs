using System.Net;
using System.Net.Sockets;
using Messenger.Core.Hosting;
using Messenger.Core.Models;
using Messenger.Core.Networking;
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

    [Fact]
    public void A_peer_address_in_our_own_subnet_wins_over_the_order_the_peer_advertised()
    {
        var local = new[] { IPNetwork.Parse("192.168.1.5/24") };
        var peer = new[] { "10.9.9.9", "169.254.10.20", "192.168.1.18" };

        Assert.Equal("192.168.1.18", NetworkAddresses.BestPeerAddress(peer, local));
    }

    [Fact]
    public void Link_local_and_loopback_peer_addresses_are_not_chosen()
    {
        var local = new[] { IPNetwork.Parse("192.168.1.5/24") };
        var peer = new[] { "169.254.3.4", "127.0.0.1", "10.0.0.7" };

        Assert.Equal("10.0.0.7", NetworkAddresses.BestPeerAddress(peer, local));
    }

    [Fact]
    public void Only_link_local_addresses_left_falls_back_to_the_first_one()
    {
        var peer = new[] { "169.254.3.4", "not-an-address" };

        Assert.Equal("169.254.3.4", NetworkAddresses.BestPeerAddress(peer, []));
        Assert.Null(NetworkAddresses.BestPeerAddress(["not-an-address"], []));
        Assert.Null(NetworkAddresses.BestPeerAddress(null));
    }

    [Fact]
    public void Advertised_local_addresses_are_lan_addresses_only()
    {
        var addresses = NetworkAddresses.LocalIPv4();

        Assert.NotEmpty(addresses);
        Assert.All(addresses, a =>
            Assert.True(NetworkAddresses.IsLanAddress(IPAddress.Parse(a)), $"{a} is not a LAN address"));
    }

    [Fact]
    public void A_macos_local_network_block_is_recognised_behind_an_http_exception()
    {
        var blocked = new HttpRequestException("No route to host",
            new SocketException((int)SocketError.HostUnreachable));

        Assert.Equal(LocalNetworkAccess.BlockedHint, LocalNetworkAccess.HintFor(blocked, onMacOS: true));
        Assert.Null(LocalNetworkAccess.HintFor(blocked, onMacOS: false));
        Assert.Null(LocalNetworkAccess.HintFor(new HttpRequestException("Connection refused",
            new SocketException((int)SocketError.ConnectionRefused)), onMacOS: true));
        Assert.Null(LocalNetworkAccess.HintFor(new TimeoutException("Sender did not respond."), onMacOS: true));
    }
}

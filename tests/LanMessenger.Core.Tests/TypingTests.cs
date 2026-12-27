using System.Collections.Concurrent;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Messaging;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Transfers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.Core.Tests;

public class TypingTests
{
    /// <summary>A connected peer whose answer to each call the test decides.</summary>
    private sealed class ScriptedConnection(Func<object?[], Task> answer) : IPeerConnection
    {
        public HubConnectionState State { get; private set; } = HubConnectionState.Disconnected;
        public event EventHandler? Closed { add { } remove { } }

        public Task StartAsync(CancellationToken ct = default)
        {
            State = HubConnectionState.Connected;
            return Task.CompletedTask;
        }

        public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) => answer(args);

        public ValueTask DisposeAsync()
        {
            State = HubConnectionState.Disconnected;
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<(MessengerNode Node, FakeTimeProvider Clock)> NodeWithPeerAsync(TestCluster cluster,
        Func<IPeerConnection> connect)
    {
        var clock = new FakeTimeProvider();
        var node = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));
        node.Connections.ConnectFactory = _ => connect();
        AddPeer(node, "1.1.0");
        return (node, clock);
    }

    /// <summary>Seen far in the future, so moving the clock does not expire it.</summary>
    private static void AddPeer(MessengerNode node, string version) => node.Peers.Upsert(new PeerInfo
    {
        NodeId = "peer", UserName = "Bob", HostName = "pc", HubPort = 1, Addresses = ["127.0.0.1"],
        AppVersion = version, LastSeenUtc = node.Options.TimeProvider.GetUtcNow().AddDays(1)
    });

    [Fact]
    public async Task A_notice_reaches_the_peer_with_the_senders_id()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));
        var seen = new ConcurrentQueue<PeerTyping>();
        b.PeerTypingChanged += (_, typing) => seen.Enqueue(typing);

        await a.NotifyTypingAsync(b.Self.NodeId, true);
        await a.NotifyTypingAsync(b.Self.NodeId, false);

        Assert.True(await TestCluster.WaitUntilAsync(() => seen.Count == 2));
        Assert.Equal([new PeerTyping(a.Self.NodeId, true), new PeerTyping(a.Self.NodeId, false)], seen);
    }

    [Fact]
    public async Task Only_the_newest_state_waits_for_a_slow_peer()
    {
        await using var cluster = new TestCluster();
        var gate = new TaskCompletionSource();
        var sent = new List<bool>();
        var (node, _) = await NodeWithPeerAsync(cluster, () => new ScriptedConnection(args =>
        {
            sent.Add((bool)args[0]!);
            return gate.Task;
        }));

        var first = node.NotifyTypingAsync("peer", true);
        _ = node.NotifyTypingAsync("peer", true);
        _ = node.NotifyTypingAsync("peer", false);
        gate.SetResult();
        await first;

        Assert.Equal([true, false], sent);
    }

    [Fact]
    public async Task An_older_peer_is_asked_once_and_again_after_its_update()
    {
        await using var cluster = new TestCluster();
        var calls = 0;
        var (node, _) = await NodeWithPeerAsync(cluster, () => new ScriptedConnection(_ =>
        {
            calls++;
            throw new HubException("Method does not exist.");
        }));

        await node.NotifyTypingAsync("peer", true);
        await node.NotifyTypingAsync("peer", false);
        Assert.Equal(1, calls);
        Assert.True(node.Connections.IsConnected("peer"), "the connection stays for messages");

        AddPeer(node, "1.2.0");
        await node.NotifyTypingAsync("peer", true);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task An_unreachable_peer_is_not_connected_to_for_every_notice()
    {
        await using var cluster = new TestCluster();
        var attempts = 0;
        var (node, clock) = await NodeWithPeerAsync(cluster, () =>
        {
            attempts++;
            throw new TimeoutException("unreachable");
        });

        await node.NotifyTypingAsync("peer", true);
        await node.NotifyTypingAsync("peer", true);
        Assert.Equal(1, attempts);

        clock.Advance(TypingNotifier.ConnectPause);
        await node.NotifyTypingAsync("peer", true);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task An_offer_whose_connection_closes_says_so_in_plain_words()
    {
        await using var cluster = new TestCluster();
        var (node, _) = await NodeWithPeerAsync(cluster,
            () => new ScriptedConnection(_ => Task.FromException(new TaskCanceledException())));
        var file = Path.Combine(cluster.Root, "a.txt");
        await File.WriteAllTextAsync(file, "x");
        var report = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        node.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.State == TransferStates.Undelivered)
                report.TrySetResult(p);
        };

        await node.SendFilesAsync(["peer"], [file]);

        Assert.Equal("Offer could not be delivered: the connection to the peer was closed.",
            (await report.Task.WaitAsync(TimeSpan.FromSeconds(10))).Error);
    }

    [Fact]
    public async Task The_setting_is_on_for_an_older_settings_file_and_is_saved()
    {
        await using var cluster = new TestCluster();
        Directory.CreateDirectory(cluster.Root);
        await File.WriteAllTextAsync(Path.Combine(cluster.Root, "settings.json"),
            """{ "SettingsVersion": 2, "UserName": "Ada" }""");
        var store = new Storage.JsonSettingsStore(cluster.Root);
        var settings = await store.LoadAsync();
        Assert.True(settings.ShowTyping);

        var changed = settings.Clone();
        changed.ShowTyping = false;
        await store.SaveAsync(changed);

        Assert.False((await store.LoadAsync()).Clone().ShowTyping);
    }
}

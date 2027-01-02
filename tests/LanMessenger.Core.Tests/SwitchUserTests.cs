using System.Security.Cryptography;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Instance;
using LanMessenger.Core.Models;
using LanMessenger.Core.Session;
using LanMessenger.Core.Transfers;
using Xunit;

namespace LanMessenger.Core.Tests;

public class SwitchUserTests
{
    private sealed class FakeSession : ISessionSource
    {
        public volatile SessionFront Front = SessionFront.Own;
        public volatile bool Throws;
        private int _reads;
        public int Reads => _reads;

        public SessionFront Read()
        {
            Interlocked.Increment(ref _reads);
            return Throws ? throw new InvalidOperationException("no session state") : Front;
        }
    }

    private static Task<bool> SeesAsync(MessengerNode node, MessengerNode peer, bool online = true) =>
        TestCluster.WaitUntilAsync(() => node.Peers.Find(peer.Self.NodeId) is not null == online, 15000);

    /// <summary>Carol sits at another computer; Alice is the user who is switched away.</summary>
    private static async Task<(MessengerNode Alice, MessengerNode Carol)> PairAsync(TestCluster cluster,
        ISessionSource? session = null)
    {
        var alice = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            sessionSource: session);
        var carol = await cluster.AddNodeAsync("Carol", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [alice]);
        TestCluster.AnnounceTo(alice, carol);
        Assert.True(await SeesAsync(alice, carol));
        Assert.True(await SeesAsync(carol, alice));
        return (alice, carol);
    }

    private static async Task AssertMessageArrivesAsync(MessengerNode from, MessengerNode to, string text)
    {
        var received = TestCluster.WaitForAsync<ChatMessage>(done => to.MessageReceived += (_, m) =>
        {
            if (m.Text == text)
                done(m);
        });
        await from.SendTextAsync([to.Self.NodeId], text);
        Assert.NotNull(await received);
    }

    // ---- what the operating system says ------------------------------------------------------

    [Theory]
    [InlineData(0, 4, SessionFront.Own)]        // in front or locked, the other account switched away
    [InlineData(4, 0, SessionFront.OtherUser)]  // switched to the other account
    [InlineData(4, 1, SessionFront.Nobody)]     // sign-in screen, or a closed Remote Desktop window
    [InlineData(4, 4, SessionFront.Nobody)]
    [InlineData(0, 0, SessionFront.Own)]        // both active on a server: not covered, stay online
    [InlineData(1, 0, SessionFront.Nobody)]
    public void Windows_session_states(int own, int other, SessionFront expected) =>
        Assert.Equal(expected, SystemSessionSource.FromWindowsSessions(2, [(0, 4), (2, own), (3, other)]));

    [Fact]
    public void Windows_without_our_session_in_the_list_is_unknown() =>
        Assert.Equal(SessionFront.Unknown, SystemSessionSource.FromWindowsSessions(9, [(0, 4), (2, 0)]));

    [Theory]
    [InlineData("alice", 501, SessionFront.Own)]
    [InlineData("bob", 502, SessionFront.OtherUser)]
    [InlineData("loginwindow", 0, SessionFront.Nobody)]
    [InlineData("_mbsetupuser", 248, SessionFront.Nobody)]
    [InlineData(null, 0, SessionFront.Nobody)]
    public void Mac_console_user(string? name, int id, SessionFront expected) =>
        Assert.Equal(expected, SystemSessionSource.FromMacConsole(name, (uint)id, 501));

    [Theory]
    [InlineData("user", 1000, SessionFront.Own)]
    [InlineData("user", 1001, SessionFront.OtherUser)]
    [InlineData("user-light", 1001, SessionFront.OtherUser)]
    [InlineData("greeter", 120, SessionFront.Nobody)]
    [InlineData(null, 0, SessionFront.Nobody)]
    public void Linux_seat(string? activeClass, int id, SessionFront expected) =>
        Assert.Equal(expected, SystemSessionSource.FromLinuxSeat(activeClass, (uint)id, 1000));

    [Fact]
    public void The_real_source_can_be_read()
    {
        var front = new SystemSessionSource().Read();
        // Linux may have no systemd or no screen (a container); the others always have an answer.
        if (!OperatingSystem.IsLinux())
            Assert.NotEqual(SessionFront.Unknown, front);
    }

    // ---- what the node does ------------------------------------------------------------------

    [Fact]
    public async Task Switching_to_another_account_and_back_hands_the_port_over_both_times()
    {
        await using var cluster = new TestCluster();
        var aliceSession = new FakeSession();
        var bobSession = new FakeSession();
        var (alice, carol) = await PairAsync(cluster, aliceSession);

        // Bob signs in on Alice's computer: same ports, and his app starts while hers still has them.
        aliceSession.Front = SessionFront.OtherUser;
        var bob = await cluster.AddNodeAsync("Bob", alice.Options.HubPort, alice.Options.DiscoveryPort, [carol],
            sessionSource: bobSession, hubPortWait: TimeSpan.FromSeconds(15));
        Assert.True(alice.IsAway);
        Assert.Empty(alice.Peers.Snapshot);
        Assert.True(await SeesAsync(carol, alice, online: false));
        Assert.True(await SeesAsync(carol, bob));
        Assert.True(await SeesAsync(bob, carol));
        await AssertMessageArrivesAsync(carol, bob, "hello Bob");

        bobSession.Front = SessionFront.OtherUser;
        aliceSession.Front = SessionFront.Own;
        Assert.True(await TestCluster.WaitUntilAsync(() => bob.IsAway && !alice.IsAway, 20000));
        Assert.True(await SeesAsync(carol, bob, online: false));
        Assert.True(await SeesAsync(carol, alice));
        Assert.True(await SeesAsync(alice, carol));
        await AssertMessageArrivesAsync(carol, alice, "welcome back");
        await AssertMessageArrivesAsync(alice, carol, "thanks");

        // And once more: a host started later must hand over like the first one.
        aliceSession.Front = SessionFront.OtherUser;
        bobSession.Front = SessionFront.Own;
        Assert.True(await TestCluster.WaitUntilAsync(() => alice.IsAway && !bob.IsAway, 20000));
        Assert.True(await SeesAsync(carol, bob));
        Assert.True(await SeesAsync(bob, carol));
        await AssertMessageArrivesAsync(carol, bob, "hello again");
    }

    [Fact]
    public async Task Without_another_user_in_front_the_node_stays_online()
    {
        await using var cluster = new TestCluster();
        var session = new FakeSession();
        var (alice, carol) = await PairAsync(cluster, session);

        foreach (var front in new[] { SessionFront.Own, SessionFront.Nobody, SessionFront.Unknown })
        {
            session.Front = front;
            var reads = session.Reads;
            Assert.True(await TestCluster.WaitUntilAsync(() => session.Reads >= reads + 2, 10000));
            Assert.False(alice.IsAway);
        }
        session.Throws = true;
        var before = session.Reads;
        Assert.True(await TestCluster.WaitUntilAsync(() => session.Reads >= before + 2, 10000));
        Assert.False(alice.IsAway);
        await AssertMessageArrivesAsync(carol, alice, "still here");
    }

    [Fact]
    public async Task While_away_a_sign_in_screen_does_not_bring_the_node_back()
    {
        await using var cluster = new TestCluster();
        var session = new FakeSession { Front = SessionFront.OtherUser };
        var alice = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            sessionSource: session);
        Assert.True(await TestCluster.WaitUntilAsync(() => alice.IsAway));

        session.Front = SessionFront.Nobody;
        var reads = session.Reads;
        Assert.True(await TestCluster.WaitUntilAsync(() => session.Reads >= reads + 2, 10000));
        Assert.True(alice.IsAway);

        // Not readable any more: better online than offline by mistake.
        session.Front = SessionFront.Unknown;
        Assert.True(await TestCluster.WaitUntilAsync(() => !alice.IsAway, 10000));
    }

    [Fact]
    public async Task A_port_that_stays_taken_is_explained_and_tried_again()
    {
        await using var cluster = new TestCluster();
        var (alice, carol) = await PairAsync(cluster);
        var notices = new List<string>();
        alice.ConnectionNotice += (_, text) => notices.Add(text);

        await alice.GoAwayAsync();
        var other = await cluster.AddNodeAsync("Other", alice.Options.HubPort, TestCluster.NextDiscoveryPort());
        for (var i = 0; i < 6; i++)
            await alice.ComeBackAsync(default);
        Assert.True(alice.IsAway);
        Assert.Contains($"port {alice.Options.HubPort} is used", Assert.Single(notices));

        await other.DisposeAsync();
        await alice.ComeBackAsync(default);
        Assert.False(alice.IsAway);
        Assert.Equal("", notices[^1]);
        Assert.True(await SeesAsync(carol, alice));
    }

    [Fact]
    public async Task A_message_that_could_not_be_sent_waits_until_the_user_is_back()
    {
        await using var cluster = new TestCluster();
        var (alice, carol) = await PairAsync(cluster);
        var alicePeer = carol.Peers.Find(alice.Self.NodeId)!;
        await alice.GoAwayAsync();
        Assert.True(await SeesAsync(carol, alice, online: false));

        // Written in the moment before Carol heard that Alice left.
        carol.Peers.Upsert(alicePeer with { LastSeenUtc = DateTimeOffset.UtcNow });
        var received = TestCluster.WaitForAsync<ChatMessage>(done => alice.MessageReceived += (_, m) => done(m), 20000);
        var sent = Assert.Single(await carol.SendTextAsync([alice.Self.NodeId], "for later"));
        Assert.Equal(MessageState.Pending, sent.State);
        carol.Peers.Remove(alice.Self.NodeId, out _);

        await alice.ComeBackAsync(default);
        Assert.Equal("for later", (await received)?.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_running_transfer_stops_and_can_be_resumed(bool receiverLeaves)
    {
        await using var cluster = new TestCluster();
        var (alice, carol) = await PairAsync(cluster);
        var (sender, receiver) = receiverLeaves ? (carol, alice) : (alice, carol);

        var source = Path.Combine(cluster.Root, "src", "large.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await using (var file = File.Create(source))
        {
            var block = RandomNumberGenerator.GetBytes(1024 * 1024);
            // More than the network buffers hold, so that the rest is still to come while the download is held.
            for (var i = 0; i < 100; i++)
                await file.WriteAsync(block);
        }

        var offered = TestCluster.WaitForAsync<FileOfferDto>(done => receiver.FileOfferReceived += (_, o) => done(o), 30000);
        var states = new System.Collections.Concurrent.ConcurrentQueue<TransferProgress>();
        // Loopback is too fast to interrupt, so the first progress report holds the download. With the usual
        // interval a fast computer is finished before there is one.
        receiver.Options.ProgressInterval = TimeSpan.Zero;
        using var goOn = new ManualResetEventSlim();
        receiver.TransferProgressChanged += (_, p) =>
        {
            states.Enqueue(p);
            if (p is { State: "downloading", BytesTransferred: > 0 })
                goOn.Wait(TimeSpan.FromSeconds(30));
        };
        var senderStates = new System.Collections.Concurrent.ConcurrentQueue<string>();
        sender.TransferProgressChanged += (_, p) => senderStates.Enqueue(p.State);
        await sender.SendFilesAsync([receiver.Self.NodeId], [source]);
        var offer = await offered;
        Assert.NotNull(offer);

        await receiver.AcceptFileOfferAsync(offer.TransferId);
        Assert.True(await TestCluster.WaitUntilAsync(() => states.Any(p => p.BytesTransferred > 0), 20000));
        // Held until she is gone: a busy computer also needs longer to stop a download than leaving waits.
        await alice.GoAwayAsync();
        goOn.Set();

        Assert.True(await TestCluster.WaitUntilAsync(() => states.Any(p => p.State == TransferStates.Failed), 20000));
        Assert.DoesNotContain(states, p => p.State is "cancelled" or "completed");
        if (receiverLeaves)
            Assert.Equal(FileTransferService.PausedText, states.Last(p => p.State == TransferStates.Failed).Error);
        else
            Assert.Equal(FileTransferService.ConnectionLostText, states.Last(p => p.State == TransferStates.Failed).Error);

        await alice.ComeBackAsync(default);
        Assert.True(await SeesAsync(receiver, sender));
        Assert.True(await SeesAsync(sender, receiver));
        // The sender was not told in time that the download stopped;
        // it learns it now, when it offers the file again.
        Assert.True(await TestCluster.WaitUntilAsync(() => senderStates.Contains(TransferStates.Failed), 20000));
        Assert.Equal(TransferStartOutcome.Started, await receiver.TryResumeTransferAsync(offer.TransferId));
        Assert.True(await TestCluster.WaitUntilAsync(() => states.Any(p => p.State == "completed"), 60000));
        Assert.True(await TestCluster.WaitUntilAsync(() => senderStates.Contains("completed"), 20000));
        var saved = states.Last(p => p.State == "completed").LocalPath!;
        Assert.Equal(new FileInfo(source).Length, new FileInfo(saved).Length);
        Assert.Empty(Directory.GetFiles(receiver.Options.DownloadDirectory, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Quitting_while_away_works_and_leaves_the_other_users_app_alone()
    {
        await using var cluster = new TestCluster();
        var session = new FakeSession { Front = SessionFront.OtherUser };
        var alice = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            sessionSource: session);
        var bob = await cluster.AddNodeAsync("Bob", alice.Options.HubPort, alice.Options.DiscoveryPort,
            hubPortWait: TimeSpan.FromSeconds(15));
        Assert.True(alice.IsAway);

        await alice.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        using var visitor = TestPeer.Create(cluster, "Visitor");
        bob.Peers.Upsert(visitor.Info);
        using var http = visitor.ClientFor(bob);
        var health = await http.GetStringAsync("/health");
        Assert.Contains(bob.Self.NodeId, health);
    }

    [Fact]
    public async Task Without_a_wait_a_taken_port_fails_at_once_as_before()
    {
        await using var cluster = new TestCluster();
        var first = await cluster.AddNodeAsync("First", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var error = await Record.ExceptionAsync(() =>
            cluster.AddNodeAsync("Second", first.Options.HubPort, TestCluster.NextDiscoveryPort()));
        Assert.NotNull(error);
        Assert.True(StartupError.IsAddressInUse(error));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        error = await Record.ExceptionAsync(() => cluster.AddNodeAsync("Third", first.Options.HubPort,
            TestCluster.NextDiscoveryPort(), hubPortWait: TimeSpan.FromSeconds(2)));
        Assert.True(error is not null && StartupError.IsAddressInUse(error));
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.5, 15);
    }
}

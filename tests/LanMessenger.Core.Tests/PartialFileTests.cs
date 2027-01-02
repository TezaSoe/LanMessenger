using System.Security.Cryptography;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using Xunit;

namespace LanMessenger.Core.Tests;

public class PartialFileTests
{
    [Fact]
    public async Task A_cancel_by_the_sender_removes_the_partial_file()
    {
        await using var cluster = new TestCluster();
        var (alice, bob, offer, held) = await HeldDownloadAsync(cluster);
        Assert.Single(Partials(bob));

        await alice.CancelOutgoingTransferAsync(offer.TransferId);
        held.Set();

        Assert.True(await TestCluster.WaitUntilAsync(() => Partials(bob).Length == 0, 20000));
        Assert.Empty(Directory.GetFiles(bob.Options.DownloadDirectory, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancel_by_the_receiver_keeps_it_until_the_sender_cancels_too(bool restart)
    {
        await using var cluster = new TestCluster();
        var (alice, bob, offer, held) = await HeldDownloadAsync(cluster);
        var cancelled = TestCluster.WaitForAsync<TransferProgress>(done =>
            bob.TransferProgressChanged += (_, p) => { if (p.State == "cancelled") done(p); }, 20000);
        bob.CancelTransfer(offer.TransferId);
        held.Set();
        Assert.NotNull(await cancelled);
        Assert.Single(Partials(bob));

        if (restart)
        {
            var folder = bob.Options.DataDirectory;
            int hub = bob.Options.HubPort, discovery = bob.Options.DiscoveryPort;
            await bob.DisposeAsync();
            bob = await cluster.AddNodeAsync("Bob", hub, discovery, [alice], dataDir: folder);
            Assert.True(await SeeEachOtherAsync(alice, bob));
            Assert.Single(Partials(bob));
        }

        await alice.CancelOutgoingTransferAsync(offer.TransferId);
        Assert.True(await TestCluster.WaitUntilAsync(() => Partials(bob).Length == 0, 20000));
    }

    private static string[] Partials(MessengerNode node) =>
        Directory.GetFiles(node.Options.DownloadDirectory, "*.part", SearchOption.AllDirectories);

    private static Task<bool> SeeEachOtherAsync(MessengerNode a, MessengerNode b) => TestCluster.WaitUntilAsync(() =>
        a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null, 20000);

    /// <summary>A download that stands still after its first bytes until the event is set.</summary>
    private static async Task<(MessengerNode Alice, MessengerNode Bob, FileOfferDto Offer, ManualResetEventSlim Held)>
        HeldDownloadAsync(TestCluster cluster)
    {
        var alice = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var bob = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [alice]);
        TestCluster.AnnounceTo(alice, bob);
        Assert.True(await SeeEachOtherAsync(alice, bob));
        var source = Path.Combine(cluster.Root, "large.bin");
        await File.WriteAllBytesAsync(source, RandomNumberGenerator.GetBytes(50 * 1024 * 1024));

        var held = new ManualResetEventSlim();
        var started = new TaskCompletionSource();
        bob.Options.ProgressInterval = TimeSpan.Zero;
        bob.TransferProgressChanged += (_, p) =>
        {
            if (p is not { State: "downloading", BytesTransferred: > 0 })
                return;
            started.TrySetResult();
            held.Wait(TimeSpan.FromSeconds(30));
        };
        var offered = TestCluster.WaitForAsync<FileOfferDto>(done => bob.FileOfferReceived += (_, o) => done(o), 30000);
        await alice.SendFilesAsync([bob.Self.NodeId], [source]);
        var offer = await offered;
        Assert.NotNull(offer);
        await bob.AcceptFileOfferAsync(offer.TransferId);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return (alice, bob, offer, held);
    }
}

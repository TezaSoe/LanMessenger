using System.Security.Cryptography;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Transfers;
using Xunit;

namespace LanMessenger.Core.Tests;

public class NicknameTests
{
    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lanmessenger-nickname-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Theory]
    [InlineData("  Ada  ", "Ada")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void A_nickname_is_trimmed_and_empty_text_means_clear(string? input, string? expected) =>
        Assert.Equal(expected, JsonNicknameStore.Normalize(input));

    [Fact]
    public void A_nickname_is_capped_at_64_text_elements_without_splitting_a_surrogate_pair()
    {
        var input = string.Concat(Enumerable.Repeat("🙂", 70));

        var normalized = JsonNicknameStore.Normalize(input);

        Assert.NotNull(normalized);
        Assert.Equal(64, normalized!.EnumerateRunes().Count());
        Assert.Equal(string.Concat(Enumerable.Repeat("🙂", 64)), normalized);
    }

    [Fact]
    public async Task Setting_clearing_and_reloading_goes_through_the_file()
    {
        using var temp = new TempDir();
        var store = new JsonNicknameStore(temp.Path);
        await store.LoadAsync();

        await store.SetNicknameAsync("node-1", "  Boss  ");
        Assert.Equal("Boss", store.GetNickname("node-1"));

        var reloaded = new JsonNicknameStore(temp.Path);
        await reloaded.LoadAsync();
        Assert.Equal("Boss", reloaded.GetNickname("node-1"));

        await reloaded.SetNicknameAsync("node-1", "   ");
        Assert.Null(reloaded.GetNickname("node-1"));

        var cleared = new JsonNicknameStore(temp.Path);
        await cleared.LoadAsync();
        Assert.Null(cleared.GetNickname("node-1"));
    }

    [Fact]
    public async Task Two_peers_with_the_same_real_name_keep_separate_nicknames()
    {
        using var temp = new TempDir();
        var store = new JsonNicknameStore(temp.Path);
        await store.LoadAsync();

        await store.SetNicknameAsync("node-a", "Left desk");
        await store.SetNicknameAsync("node-b", "Right desk");

        var reloaded = new JsonNicknameStore(temp.Path);
        await reloaded.LoadAsync();
        Assert.Equal("Left desk", reloaded.GetNickname("node-a"));
        Assert.Equal("Right desk", reloaded.GetNickname("node-b"));
    }

    [Fact]
    public async Task A_corrupt_file_starts_empty_and_can_be_written_again()
    {
        using var temp = new TempDir();
        var path = System.IO.Path.Combine(temp.Path, "nicknames.json");
        await File.WriteAllTextAsync(path, "{ not json");
        var store = new JsonNicknameStore(temp.Path);

        await store.LoadAsync();

        Assert.Null(store.GetNickname("node-1"));
        await store.SetNicknameAsync("node-1", "Ada");
        var reloaded = new JsonNicknameStore(temp.Path);
        await reloaded.LoadAsync();
        Assert.Equal("Ada", reloaded.GetNickname("node-1"));
    }

    /// <summary>
    /// Nicknames never leave this computer, so the received-files layout still uses the real name.
    /// </summary>
    [Fact]
    public async Task A_nickname_does_not_change_the_received_files_folder()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));

        var store = new JsonNicknameStore(System.IO.Path.Combine(cluster.Root, "app-data"));
        await store.LoadAsync();
        await store.SetNicknameAsync(a.Self.NodeId, "Boss");

        var source = System.IO.Path.Combine(cluster.Root, "src", "notes.txt");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(source)!);
        await File.WriteAllBytesAsync(source, RandomNumberGenerator.GetBytes(4096));

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var completed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId && progress.State == "completed")
                completed.TrySetResult(progress);
        };
        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var date = b.Options.TimeProvider.GetLocalNow().ToString("yyyy-MM-dd");
        var expected = System.IO.Path.Combine(b.Options.DownloadDirectory,
            FileTransferService.SanitizeSegment("Alice"), date, "notes.txt");
        Assert.True(File.Exists(expected));
        Assert.False(Directory.Exists(System.IO.Path.Combine(b.Options.DownloadDirectory, "Boss")));
    }
}

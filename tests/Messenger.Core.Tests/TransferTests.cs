using System.Net;
using System.Security.Cryptography;
using Messenger.Core.Hubs;
using Messenger.Core.Transfers;
using Xunit;

namespace Messenger.Core.Tests;

public class TransferTests
{
    private static async Task<string> CreateFileAsync(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = RandomNumberGenerator.GetBytes(bytes);
        await File.WriteAllBytesAsync(path, data);
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    private static string Destination(string root, string sender, string title, string relative) =>
        Path.Combine(root, FileTransferService.SanitizeSegment(sender), FileTransferService.SanitizeSegment(title),
            Path.Combine(relative.Split('/').Select(FileTransferService.SanitizeSegment).ToArray()));

    private static async Task<(TestCluster Cluster, Hosting.MessengerNode A, Hosting.MessengerNode B)> PairAsync()
    {
        var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));
        return (cluster, a, b);
    }

    [Fact]
    public async Task File_transfer_completes_with_matching_hash()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "notes.txt");
        var hash = await CreateFileAsync(source, 64 * 1024);

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);

        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Alice", offer.FromName);

        var completed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId && progress.State == "completed" &&
                progress.FileName == offer.Title)
                completed.TrySetResult(progress);
        };

        Assert.True(await b.Transfers.AcceptAsync(offer.TransferId));
        var done = await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(offer.TotalBytes, done.BytesTransferred);

        var destination = Destination(b.Options.DownloadDirectory, "Alice", offer.Title, "notes.txt");
        Assert.True(File.Exists(destination));
        Assert.Equal(hash, Convert.ToHexString(await SHA256.HashDataAsync(File.OpenRead(destination))).ToLowerInvariant());
        Assert.False(File.Exists(destination + ".part"));
    }

    [Fact]
    public async Task Folder_transfer_preserves_relative_structure()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var folder = Path.Combine(cluster.Root, "src", "photos");
        await CreateFileAsync(Path.Combine(folder, "one.jpg"), 1024);
        await CreateFileAsync(Path.Combine(folder, "nested", "two.jpg"), 2048);

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [folder]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId && progress.State == "completed" &&
                progress.FileName == offer.Title)
                completed.TrySetResult();
        };

        await b.Transfers.AcceptAsync(offer.TransferId);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var root = Path.Combine(b.Options.DownloadDirectory, "Alice", offer.Title);
        Assert.True(File.Exists(Path.Combine(root, "photos", "one.jpg")));
        Assert.True(File.Exists(Path.Combine(root, "photos", "nested", "two.jpg")));
    }

    [Fact]
    public async Task Interrupted_download_resumes_from_partial_file()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "big.bin");
        var hash = await CreateFileAsync(source, 2 * 1024 * 1024);

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var destination = Destination(b.Options.DownloadDirectory, "Alice", offer.Title, "big.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var all = await File.ReadAllBytesAsync(source);
        await File.WriteAllBytesAsync(destination + ".part", all[..(512 * 1024)]);

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId && progress.State == "completed" &&
                progress.FileName == offer.Title)
                completed.TrySetResult();
        };

        await b.Transfers.AcceptAsync(offer.TransferId);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var actual = await File.ReadAllBytesAsync(destination);
        Assert.Equal(new FileInfo(source).Length, actual.Length);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(actual)).ToLowerInvariant());
    }

    [Fact]
    public async Task Rejected_offer_is_reported_to_sender()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "reject.txt");
        await CreateFileAsync(source, 128);

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var declined = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId && progress.State == "declined")
                declined.TrySetResult(progress);
        };

        await b.Transfers.RejectAsync(offer.TransferId);
        var result = await declined.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("declined", result.State);
    }

    [Fact]
    public async Task Http_endpoint_serves_range_requests_and_rejects_bad_tokens()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "range.bin");
        await CreateFileAsync(source, 4096);
        var bytes = await File.ReadAllBytesAsync(source);

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var entry = offer.Files.Single();

        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = Uri.EscapeDataString(a.Authenticator.BuildDownloadSignature(b.Self.NodeId, ts));
        var url = $"http://127.0.0.1:{a.Options.HubPort}/files/{offer.TransferId:N}/{entry.FileId}" +
                  $"?token={Uri.EscapeDataString(entry.AccessToken)}&nodeId={b.Self.NodeId}&ts={ts}&sig={sig}";

        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(100, 199);
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(100, body.Length);
        Assert.Equal(bytes[100..200], body);

        var badUrl = url.Replace(Uri.EscapeDataString(entry.AccessToken), "wrong-token");
        using var badResponse = await http.GetAsync(badUrl);
        Assert.Equal(HttpStatusCode.Forbidden, badResponse.StatusCode);
    }

    [Fact]
    public async Task Fifty_megabyte_transfer_roundtrips_intact()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "fifty.bin");
        var hash = await CreateFileAsync(source, 50 * 1024 * 1024);

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId && progress.State == "completed" &&
                progress.FileName == offer.Title)
                completed.TrySetResult();
        };

        await b.Transfers.AcceptAsync(offer.TransferId);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(90));

        var destination = Destination(b.Options.DownloadDirectory, "Alice", offer.Title, "fifty.bin");
        await using var stream = File.OpenRead(destination);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
        Assert.Equal(hash, actual);
    }
}

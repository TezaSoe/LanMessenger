using System.Net;
using System.Security.Cryptography;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Transfers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LanMessenger.Core.Tests;

public class TransferTests
{
    private static async Task<string> CreateFileAsync(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = RandomNumberGenerator.GetBytes(bytes);
        await File.WriteAllBytesAsync(path, data);
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    /// <summary>Where the receiver files an incoming file, dated by the receiver's own clock.</summary>
    private static string Destination(Hosting.MessengerNode receiver, string sender, string relative) =>
        Path.Combine(receiver.Options.DownloadDirectory, FileTransferService.SanitizeSegment(sender),
            receiver.Options.TimeProvider.GetLocalNow().ToString("yyyy-MM-dd"),
            Path.Combine(relative.Split('/').Select(FileTransferService.SanitizeSegment).ToArray()));

    private static async Task<(TestCluster Cluster, Hosting.MessengerNode A, Hosting.MessengerNode B)> PairAsync()
    {
        var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        await WaitForEachOtherAsync(a, b);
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

        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
        var done = await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(offer.TotalBytes, done.BytesTransferred);

        var destination = Destination(b, "Alice", "notes.txt");
        Assert.True(File.Exists(destination));
        Assert.Equal(hash, Convert.ToHexString(await SHA256.HashDataAsync(File.OpenRead(destination))).ToLowerInvariant());
        Assert.False(File.Exists(destination + ".part"));
    }

    [Fact]
    public async Task Received_files_are_saved_under_the_local_receive_date()
    {
        await using var cluster = new TestCluster();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 3, 4, 5, 6, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);

        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock, heartbeatInterval: TimeSpan.FromHours(1));

        var source = Path.Combine(cluster.Root, "src", "dated.txt");
        await CreateFileAsync(source, 128);
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(a.Self.NodeId) is not null));

        var completed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.State == "completed") completed.TrySetResult(p);
        };

        var offer = await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        Assert.NotNull(offer);
        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var expected = Path.Combine(b.Options.DownloadDirectory, "Alice", "2026-03-04", "dated.txt");
        Assert.True(File.Exists(expected), $"expected the file under the receive-date folder: {expected}");
    }

    [Fact]
    public async Task An_offer_for_a_conversation_that_is_not_open_is_stored_against_the_sender()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "report.txt");
        await CreateFileAsync(source, 2048);

        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.OfferReceived += (_, offer) => offerTcs.TrySetResult(offer);

        // Bob never opens Alice's conversation and never accepts: the offer must still be kept.
        await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, [source]);
        var offer = await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId))
                .Any(t => t.Id == offer.TransferId && t.State == "offered")));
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

        var root = Destination(b, "Alice", ".");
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

        var destination = Destination(b, "Alice", "big.bin");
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

        var destination = Destination(b, "Alice", "fifty.bin");
        await using var stream = File.OpenRead(destination);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
        Assert.Equal(hash, actual);
    }

    private static async Task<FileOfferDto> OfferAsync(Hosting.MessengerNode a, Hosting.MessengerNode b, params string[] paths)
    {
        var offerTcs = new TaskCompletionSource<FileOfferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<FileOfferDto> handler = (_, offer) => offerTcs.TrySetResult(offer);
        // A delivery that fails is only reported on the sender's card, so it has to fail the test
        // with its reason here instead of showing up as an offer that never arrived.
        EventHandler<TransferProgress> failure = (_, p) =>
        {
            if (p.State is TransferStates.Failed or TransferStates.Undelivered)
                offerTcs.TrySetException(new InvalidOperationException(p.Error ?? "The offer failed."));
        };
        b.Transfers.OfferReceived += handler;
        a.Transfers.ProgressChanged += failure;
        try
        {
            await a.Transfers.SendFilesAsync(a.Peers.Find(b.Self.NodeId)!, paths);
            return await offerTcs.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            a.Transfers.ProgressChanged -= failure;
            b.Transfers.OfferReceived -= handler;
        }
    }

    private static async Task<TransferProgress> FinishAsync(Hosting.MessengerNode b, FileOfferDto offer)
    {
        var reports = new System.Collections.Concurrent.ConcurrentQueue<TransferProgress>();
        EventHandler<TransferProgress> handler = (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                reports.Enqueue(p);
        };
        b.Transfers.ProgressChanged += handler;
        try
        {
            Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
            // Wait for the summary report (named after the offer), not a per-file one, so every file
            // of a folder transfer is on disk when the test looks.
            Assert.True(await TestCluster.WaitUntilAsync(() =>
                reports.Any(r => r.FileName == offer.Title &&
                    (r.State == "skipped"
                    || (r.State == "failed" && r.Error is not null)
                    || (r.State == "completed" && r.LocalPath is not null &&
                        (File.Exists(r.LocalPath) || Directory.Exists(r.LocalPath))))), 20000));
            return reports.Last(r => r.FileName == offer.Title);
        }
        finally
        {
            b.Transfers.ProgressChanged -= handler;
        }
    }

    [Fact]
    public async Task Received_file_is_saved_directly_in_the_sender_folder()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "Screenshot 2026-12-13 at 10.00.00.png");
        await CreateFileAsync(source, 2048);
        var offer = await OfferAsync(a, b, source);

        var done = await FinishAsync(b, offer);
        var expected = Destination(b, "Alice", Path.GetFileName(source));

        Assert.Equal("completed", done.State);
        Assert.True(File.Exists(expected));
        Assert.False(Directory.Exists(expected), "a single file must not be wrapped in a folder named like itself");
        Assert.False(Directory.Exists(Destination(b, "Alice", offer.Title)));
    }

    [Fact]
    public async Task Multiple_files_are_saved_directly_in_the_sender_folder()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var one = Path.Combine(cluster.Root, "src", "one.txt");
        var two = Path.Combine(cluster.Root, "src", "two.txt");
        await CreateFileAsync(one, 512);
        await CreateFileAsync(two, 512);
        var offer = await OfferAsync(a, b, one, two);

        var done = await FinishAsync(b, offer);
        var folder = Destination(b, "Alice", ".");

        Assert.Equal("completed", done.State);
        Assert.True(File.Exists(Path.Combine(folder, "one.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "two.txt")));
        Assert.False(Directory.Exists(Path.Combine(folder, $"Files from Alice")));
    }

    [Fact]
    public async Task Sent_folder_keeps_its_name_with_its_own_structure()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var folder = Path.Combine(cluster.Root, "src", "Holiday");
        await CreateFileAsync(Path.Combine(folder, "a.jpg"), 256);
        await CreateFileAsync(Path.Combine(folder, "nested", "b.jpg"), 256);
        var offer = await OfferAsync(a, b, folder);

        await FinishAsync(b, offer);
        var senderRoot = Destination(b, "Alice", ".");

        Assert.True(File.Exists(Path.Combine(senderRoot, "Holiday", "a.jpg")));
        Assert.True(File.Exists(Path.Combine(senderRoot, "Holiday", "nested", "b.jpg")));
        Assert.False(Directory.Exists(Path.Combine(senderRoot, "Holiday", "Holiday")), "no second wrapper folder");
    }

    [Fact]
    public async Task Name_conflict_defaults_to_keeping_both_without_a_resolver()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "notes.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var existing = Destination(b, "Alice", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        await File.WriteAllTextAsync(existing, "keep me");

        await FinishAsync(b, offer);

        Assert.Equal("keep me", await File.ReadAllTextAsync(existing));
        var copy = Destination(b, "Alice", "notes (1).txt");
        Assert.True(File.Exists(copy));
        Assert.Equal(new FileInfo(source).Length, new FileInfo(copy).Length);
    }

    [Fact]
    public async Task Name_conflict_replace_overwrites_only_when_asked()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "report.bin");
        var hash = await CreateFileAsync(source, 4096);
        var offer = await OfferAsync(a, b, source);

        var existing = Destination(b, "Alice", "report.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        await File.WriteAllTextAsync(existing, "old");

        var asked = new List<NameConflictRequest>();
        b.Transfers.ConflictResolver = (request, _) =>
        {
            lock (asked) asked.Add(request);
            return Task.FromResult(new NameConflictDecision(NameConflictAction.Replace));
        };

        await FinishAsync(b, offer);

        Assert.Single(asked);
        Assert.Equal("report.bin", asked[0].Name);
        Assert.False(asked[0].IsFolder);
        var actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(existing))).ToLowerInvariant();
        Assert.Equal(hash, actual);
        Assert.False(File.Exists(existing + " (1).bin"));
    }

    [Fact]
    public async Task Name_conflict_skip_leaves_the_existing_file_alone()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "skip.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var existing = Destination(b, "Alice", "skip.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        await File.WriteAllTextAsync(existing, "untouched");

        b.Transfers.ConflictResolver = (_, _) => Task.FromResult(new NameConflictDecision(NameConflictAction.Skip));

        var done = await FinishAsync(b, offer);

        Assert.Equal("skipped", done.State);
        Assert.Equal("untouched", await File.ReadAllTextAsync(existing));
        Assert.False(File.Exists(Destination(b, "Alice", "skip (1).txt")));
    }

    [Fact]
    public async Task Apply_to_all_asks_once_for_a_multi_file_transfer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var one = Path.Combine(cluster.Root, "src", "alpha.txt");
        var two = Path.Combine(cluster.Root, "src", "beta.txt");
        await CreateFileAsync(one, 512);
        await CreateFileAsync(two, 512);
        var offer = await OfferAsync(a, b, one, two);

        var senderRoot = Destination(b, "Alice", ".");
        Directory.CreateDirectory(senderRoot);
        await File.WriteAllTextAsync(Path.Combine(senderRoot, "alpha.txt"), "old alpha");
        await File.WriteAllTextAsync(Path.Combine(senderRoot, "beta.txt"), "old beta");

        var asked = 0;
        b.Transfers.ConflictResolver = (_, _) =>
        {
            Interlocked.Increment(ref asked);
            return Task.FromResult(new NameConflictDecision(NameConflictAction.KeepBoth, ApplyToAll: true));
        };

        await FinishAsync(b, offer);

        Assert.Equal(1, asked);
        Assert.Equal("old alpha", await File.ReadAllTextAsync(Path.Combine(senderRoot, "alpha.txt")));
        Assert.Equal("old beta", await File.ReadAllTextAsync(Path.Combine(senderRoot, "beta.txt")));
        Assert.True(File.Exists(Path.Combine(senderRoot, "alpha (1).txt")));
        Assert.True(File.Exists(Path.Combine(senderRoot, "beta (1).txt")));
    }

    [Fact]
    public async Task Folder_conflict_is_asked_once_and_keeps_both_trees()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var folder = Path.Combine(cluster.Root, "src", "Photos");
        await CreateFileAsync(Path.Combine(folder, "one.jpg"), 256);
        await CreateFileAsync(Path.Combine(folder, "sub", "two.jpg"), 256);
        var offer = await OfferAsync(a, b, folder);

        var senderRoot = Destination(b, "Alice", ".");
        Directory.CreateDirectory(Path.Combine(senderRoot, "Photos"));
        await File.WriteAllTextAsync(Path.Combine(senderRoot, "Photos", "old.txt"), "old");

        var asked = new List<NameConflictRequest>();
        b.Transfers.ConflictResolver = (request, _) =>
        {
            lock (asked) asked.Add(request);
            return Task.FromResult(new NameConflictDecision(NameConflictAction.KeepBoth));
        };

        await FinishAsync(b, offer);

        Assert.Single(asked);
        Assert.True(asked[0].IsFolder);
        Assert.Equal("Photos", asked[0].Name);
        Assert.Equal("old", await File.ReadAllTextAsync(Path.Combine(senderRoot, "Photos", "old.txt")));
        Assert.True(File.Exists(Path.Combine(senderRoot, "Photos (1)", "one.jpg")));
        Assert.True(File.Exists(Path.Combine(senderRoot, "Photos (1)", "sub", "two.jpg")));
    }

    [Fact]
    public async Task Sender_is_told_when_the_receiver_downloads_and_finishes()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "status.bin");
        await CreateFileAsync(source, 8 * 1024 * 1024);

        var senderReports = new System.Collections.Concurrent.ConcurrentQueue<TransferProgress>();
        a.Transfers.ProgressChanged += (_, p) => senderReports.Enqueue(p);

        var offer = await OfferAsync(a, b, source);
        await FinishAsync(b, offer);

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            senderReports.Any(r => r.TransferId == offer.TransferId && r.State == "completed"), 20000));

        var states = senderReports.Where(r => r.TransferId == offer.TransferId).Select(r => r.State).ToList();
        Assert.Contains("accepted", states);
        Assert.Contains("downloading", states);

        var completed = senderReports.Last(r => r.TransferId == offer.TransferId && r.State == "completed");
        Assert.Equal(offer.TotalBytes, completed.BytesTransferred);
        Assert.Equal("Bob", completed.PeerName);
    }

    [Fact]
    public async Task Receiver_reports_the_saved_file_on_completion()
    {
        // The card's "Show in folder" gate checks this path: a folder made it report "File not found"
        // for a file that was right there.
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "saved.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var done = await FinishAsync(b, offer);

        Assert.Equal(Path.GetFullPath(Destination(b, "Alice", "saved.txt")),
            done.LocalPath);
        Assert.True(File.Exists(done.LocalPath));
    }

    [Fact]
    public async Task Receiver_reports_the_keep_both_name_of_a_renamed_file()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "report.txt");
        await CreateFileAsync(source, 512);
        var existing = Destination(b, "Alice", "report.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        await File.WriteAllTextAsync(existing, "older");

        b.Transfers.ConflictResolver = (_, _) =>
            Task.FromResult(new NameConflictDecision(NameConflictAction.KeepBoth));
        var offer = await OfferAsync(a, b, source);

        var done = await FinishAsync(b, offer);

        Assert.Equal(Path.GetFullPath(Destination(b, "Alice", "report (1).txt")),
            done.LocalPath);
        Assert.Equal(512, new FileInfo(done.LocalPath!).Length);
        Assert.Equal("older", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task Receiver_reports_the_folder_for_a_folder_transfer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var folder = Path.Combine(cluster.Root, "src", "Photos");
        await CreateFileAsync(Path.Combine(folder, "one.png"), 256);
        var offer = await OfferAsync(a, b, folder);

        var done = await FinishAsync(b, offer);

        Assert.Equal(Path.GetFullPath(Destination(b, "Alice", "Photos")),
            done.LocalPath);
        Assert.True(Directory.Exists(done.LocalPath));
    }

    [Fact]
    public async Task Sender_reports_its_own_file_as_a_preview_and_the_recipient_as_the_peer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "preview.png");
        await CreateFileAsync(source, 128);
        var offered = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.State == "offered")
                offered.TrySetResult(p);
        };

        await OfferAsync(a, b, source);
        var progress = await offered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(progress.IsIncoming);
        Assert.Equal(b.Self.NodeId, progress.PeerNodeId);
        Assert.Equal(Path.GetFullPath(source), progress.LocalPath);
    }

    [Fact]
    public async Task Receiver_progress_names_the_sender_as_its_peer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "incoming.png");
        await CreateFileAsync(source, 128);
        var offer = await OfferAsync(a, b, source);

        var done = await FinishAsync(b, offer);

        Assert.True(done.IsIncoming);
        Assert.Equal(a.Self.NodeId, done.PeerNodeId);
    }

    [Fact]
    public async Task Receiver_fails_fast_when_sender_stops_answering()
    {
        // The sender's hub is stopped right after the offer arrives, so the receiver's connect
        // is refused immediately: the transfer must fail with a reason, never hang at 0 B.
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "stall.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var failed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "failed")
                failed.TrySetResult(p);
        };

        // A sender that crashed says no goodbye, so the receiver still lists it as online.
        var sender = b.Peers.Find(a.Self.NodeId)!;
        a.Options.UnicastTargets.Clear();
        await a.StopAsync();
        b.Peers.Upsert(sender with { LastSeenUtc = DateTimeOffset.UtcNow });
        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
        var result = await failed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("did not respond", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sender_cancel_reaches_the_receiver_as_cancelled_and_is_persisted_with_the_peer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "take-back.txt");
        await CreateFileAsync(source, 128);
        var offer = await OfferAsync(a, b, source);

        var senderStates = new System.Collections.Concurrent.ConcurrentQueue<TransferProgress>();
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                senderStates.Enqueue(p);
        };
        var receiverStates = new System.Collections.Concurrent.ConcurrentQueue<string>();
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                receiverStates.Enqueue(p.State);
        };

        await a.Transfers.CancelOutgoingAsync(offer.TransferId);

        Assert.True(await TestCluster.WaitUntilAsync(() => receiverStates.Contains("cancelledBySender")));
        Assert.DoesNotContain("declined", receiverStates);
        Assert.DoesNotContain("declined", senderStates.Select(p => p.State));

        var cancelled = senderStates.Last(p => p.State == "cancelled");
        Assert.Equal(b.Self.NodeId, cancelled.PeerNodeId);
        Assert.False(cancelled.IsIncoming);

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await a.GetTransfersAsync(b.Self.NodeId)).Any(t => t.Id == offer.TransferId && t.State == "cancelled")));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).Any(t => t.Id == offer.TransferId && t.State == "cancelledBySender")));

        // The persisted rows carry the date, so the From/To filter can find them again.
        var now = DateTimeOffset.UtcNow;
        Assert.Contains(await a.GetTransferRangeAsync(b.Self.NodeId, now.AddMinutes(-5), now.AddMinutes(1)),
            t => t.Id == offer.TransferId);
        Assert.Empty(await a.GetTransferRangeAsync(b.Self.NodeId, now.AddMinutes(1), now.AddMinutes(5)));
    }

    [Fact]
    public async Task A_declined_offer_is_persisted_on_both_sides_with_the_right_peer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "not-wanted.txt");
        await CreateFileAsync(source, 128);
        var offer = await OfferAsync(a, b, source);

        var senderDeclined = new System.Collections.Concurrent.ConcurrentQueue<TransferProgress>();
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "declined")
                senderDeclined.Enqueue(p);
        };
        var receiverDeclined = new System.Collections.Concurrent.ConcurrentQueue<string>();
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "declined")
                receiverDeclined.Enqueue(p.State);
        };

        await b.Transfers.RejectAsync(offer.TransferId);

        Assert.True(await TestCluster.WaitUntilAsync(() => !senderDeclined.IsEmpty));
        var declined = senderDeclined.First();
        Assert.Equal(b.Self.NodeId, declined.PeerNodeId);
        Assert.False(declined.IsIncoming);

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).Any(t => t.Id == offer.TransferId && t.State == "declined")));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await a.GetTransfersAsync(b.Self.NodeId)).Any(t => t.Id == offer.TransferId && t.State == "declined")));
    }

    [Fact]
    public async Task Declining_after_a_sender_cancel_cannot_turn_the_card_into_declined()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "late-decline.txt");
        await CreateFileAsync(source, 128);
        var offer = await OfferAsync(a, b, source);

        var receiverStates = new System.Collections.Concurrent.ConcurrentQueue<string>();
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                receiverStates.Enqueue(p.State);
        };
        var senderStates = new System.Collections.Concurrent.ConcurrentQueue<string>();
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                senderStates.Enqueue(p.State);
        };

        await a.Transfers.CancelOutgoingAsync(offer.TransferId);
        Assert.True(await TestCluster.WaitUntilAsync(() => receiverStates.Contains("cancelledBySender")));

        // The receiver's card was gone, but a late Reject must change nothing anywhere.
        await b.Transfers.RejectAsync(offer.TransferId);
        await Task.Delay(400);

        Assert.DoesNotContain("declined", receiverStates);
        Assert.DoesNotContain("declined", senderStates);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "cancelledBySender");
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, "cancelled");
    }

    [Fact]
    public async Task An_offer_that_cannot_be_delivered_is_marked_undelivered_with_a_reason()
    {
        // When the connection or hub call fails, the sender must see the offer fail with a reason,
        // never a silent "offered" card. SendFilesAsync itself now reports and returns the offer.
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "undelivered.txt");
        await CreateFileAsync(source, 1024);

        var peer = a.Peers.Find(b.Self.NodeId)!;
        await a.StopAsync(); // the sender's own hub is gone: the offer cannot reach anyone

        var failed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.State == "undelivered" && !string.IsNullOrEmpty(p.Error))
                failed.TrySetResult(p);
        };

        var offer = await a.Transfers.SendFilesAsync(peer, [source]);
        Assert.NotNull(offer);
        var result = await failed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains("deliver", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_sender_can_cancel_an_offered_transfer_and_the_receiver_sees_it_cancelled()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "cancel-me.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var receiverCancelled = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "cancelledBySender")
                receiverCancelled.TrySetResult(p);
        };

        await a.Transfers.CancelOutgoingAsync(offer.TransferId);

        var result = await receiverCancelled.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(result.IsIncoming);
        Assert.Equal("Cancelled by the sender", result.Error);
    }

    private static async Task AssertStoredStateAsync(Hosting.MessengerNode node, string peerNodeId, Guid transferId, string state)
    {
        // Snapshots are saved off the UI thread, so the row can trail the card by a moment; wait
        // for the expected state instead of reading once and racing the write.
        string? actual = null;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var records = await node.GetTransfersAsync(peerNodeId);
            actual = records.SingleOrDefault(r => r.Id == transferId)?.State ?? "(missing)";
            if (actual == state)
                return;
            await Task.Delay(100);
        }
        Assert.Equal(state, actual);
    }

    [Fact]
    public async Task The_receiver_can_cancel_an_offer_before_accepting_and_the_sender_sees_it_declined()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "not-accepted.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var senderDeclined = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "declined")
                senderDeclined.TrySetResult(p);
        };

        await b.Transfers.CancelAsync(offer.TransferId);

        var result = await senderDeclined.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(result.IsIncoming);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "declined");
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, "declined");
    }

    [Fact]
    public async Task The_receiver_can_cancel_a_running_download_and_both_sides_show_cancelled()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "big.bin");
        await CreateFileAsync(source, 4 * 1024 * 1024);
        var offer = await OfferAsync(a, b, source);

        var receiverCancelled = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        var senderNotified = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "cancelled")
                receiverCancelled.TrySetResult(p);
        };
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "cancelledByReceiver")
                senderNotified.TrySetResult(p);
        };

        await b.Transfers.AcceptAsync(offer.TransferId);
        await b.Transfers.CancelAsync(offer.TransferId);

        await receiverCancelled.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var senderResult = await senderNotified.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("Cancelled by the receiver", senderResult.Error);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "cancelled");
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, "cancelledByReceiver");
    }

    [Fact]
    public async Task A_late_cancelled_report_does_not_overwrite_cancelled_by_sender()
    {
        // Cancelling before accepting must be final: even if a plain "cancelled" arrives afterwards
        // (e.g. from a racing download task), the receiver's card and store keep the first final state.
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "race.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var receiverCancelled = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "cancelledBySender")
                receiverCancelled.TrySetResult(p);
        };

        await a.Transfers.CancelOutgoingAsync(offer.TransferId);
        await receiverCancelled.Task.WaitAsync(TimeSpan.FromSeconds(15));

        // A late report of the plain "cancelled" state must not replace "cancelledBySender".
        typeof(Transfers.FileTransferService)
            .GetMethod("Report", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(b.Transfers, [offer, offer.Title, 0L, "cancelled", null, null, true]);

        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "cancelledBySender");
    }

    [Fact]
    public async Task A_sender_cancel_reaches_each_recipient_card_separately()
    {
        var (cluster, a, b, c) = await PairThreeAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "multi.txt");
        await CreateFileAsync(source, 1024);
        var offerB = await OfferAsync(a, b, source);
        var offerC = await OfferAsync(a, c, source);

        var bCancelled = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offerB.TransferId && p.State == "cancelledBySender")
                bCancelled.TrySetResult(p);
        };

        // Cancelling to Bob must not disturb Carol's card.
        await a.Transfers.CancelOutgoingAsync(offerB.TransferId);
        await bCancelled.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await AssertStoredStateAsync(c, a.Self.NodeId, offerC.TransferId, "offered");
    }

    private static async Task<(TestCluster Cluster, Hosting.MessengerNode A, Hosting.MessengerNode B, Hosting.MessengerNode C)> PairThreeAsync()
    {
        var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        var c = await cluster.AddNodeAsync("Carol", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && a.Peers.Find(c.Self.NodeId) is not null &&
            b.Peers.Find(a.Self.NodeId) is not null && c.Peers.Find(a.Self.NodeId) is not null));
        return (cluster, a, b, c);
    }

    [Fact]
    public async Task Cancelling_to_an_unreachable_receiver_still_cancels_locally()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "offline.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var locallyCancelled = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "cancelled")
                locallyCancelled.TrySetResult(p);
        };

        await b.StopAsync();
        await a.Transfers.CancelOutgoingAsync(offer.TransferId);

        var local = await locallyCancelled.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("Cancelled by you", local.Error);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, "cancelled");
    }

    [Fact]
    public async Task The_sender_can_cancel_a_running_download_and_both_sides_show_it()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "huge.bin");
        await CreateFileAsync(source, 32 * 1024 * 1024);
        var offer = await OfferAsync(a, b, source);

        var downloading = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receiverCancelled = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        var senderCancelled = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId != offer.TransferId)
                return;
            if (p.State == "downloading")
                downloading.TrySetResult(p);
            if (p.State is "cancelledBySender" or "completed")
                receiverCancelled.TrySetResult(p);
        };
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State is "cancelled" or "completed")
                senderCancelled.TrySetResult(p);
        };

        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
        await downloading.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await a.Transfers.CancelOutgoingAsync(offer.TransferId);

        var receiverResult = await receiverCancelled.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var senderResult = await senderCancelled.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("cancelledBySender", receiverResult.State);
        Assert.Equal("Cancelled by the sender", receiverResult.Error);
        Assert.Equal("cancelled", senderResult.State);
        Assert.Equal("Cancelled by you", senderResult.Error);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "cancelledBySender");
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, "cancelled");
    }

    [Fact]
    public async Task The_senders_own_cancel_never_comes_back_as_cancelled_by_the_sender()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "own-cancel.txt");
        await CreateFileAsync(source, 128);
        var offer = await OfferAsync(a, b, source);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<(string State, string? Error)>();
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                seen.Enqueue((p.State, p.Error));
        };

        // What an older peer sends back, before our own report is made.
        a.Events.RaiseTransferStatus(new TransferStatus
        {
            TransferId = offer.TransferId,
            FromNodeId = b.Self.NodeId,
            State = TransferStates.CancelledBySender,
            FileName = "own-cancel.txt",
            Error = "Cancelled by the sender"
        });
        await a.Transfers.CancelOutgoingAsync(offer.TransferId);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.CancelledBySender);

        Assert.Equal((TransferStates.Cancelled, "Cancelled by you"), Assert.Single(seen));
    }

    [Fact]
    public async Task A_status_that_arrives_right_after_the_senders_cancel_does_not_reopen_the_saved_card()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        for (var i = 0; i < 5; i++)
        {
            var source = Path.Combine(cluster.Root, "src", $"late-status{i}.txt");
            await CreateFileAsync(source, 128);
            var offer = await OfferAsync(a, b, source);

            await a.Transfers.CancelOutgoingAsync(offer.TransferId);
            // The cancel is reported, but its write may still be waiting: the late report must not
            // read the row as it was before and win over it.
            a.Events.RaiseTransferStatus(new TransferStatus
            {
                TransferId = offer.TransferId,
                FromNodeId = b.Self.NodeId,
                State = TransferStates.Downloading,
                FileName = "late-status.txt",
                BytesTransferred = 64,
                TotalBytes = 128
            });

            await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Cancelled);
        }
    }

    [Fact]
    public async Task A_sender_cancel_that_races_the_receivers_decline_wins_on_both_sides()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "race.bin");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        // Both arrive at the same moment: the receiver declines while the sender pulls it back.
        var reject = b.Transfers.RejectAsync(offer.TransferId);
        var cancel = a.Transfers.CancelOutgoingAsync(offer.TransferId);
        await Task.WhenAll(reject, cancel);
        await Task.Delay(600);

        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "cancelledBySender");
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, "cancelled");
        Assert.DoesNotContain(await a.GetTransfersAsync(b.Self.NodeId),
            t => t.Id == offer.TransferId && t.State == "declined");
    }

    [Fact]
    public async Task A_receiver_can_resume_after_cancelling_their_own_download()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "resume.bin");
        var hash = await CreateFileAsync(source, 4 * 1024 * 1024);
        var offer = await OfferAsync(a, b, source);

        var receiverCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var receiverDone = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        var senderDone = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId != offer.TransferId)
                return;
            if (p.State == "cancelled")
                receiverCancelled.TrySetResult();
            if (p.State == "completed")
                receiverDone.TrySetResult(p);
        };
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId && p.State == "completed")
                senderDone.TrySetResult(p);
        };

        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
        await b.Transfers.CancelAsync(offer.TransferId);
        await receiverCancelled.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "cancelled");

        await b.Transfers.ResumeAsync(offer.TransferId);

        var done = await receiverDone.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("completed", done.State);
        var senderResult = await senderDone.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("completed", senderResult.State);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, "completed");
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, "completed");

        var saved = Destination(b, "Alice", offer.Title);
        Assert.True(File.Exists(saved), $"expected {saved}");
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(saved))).ToLowerInvariant());
    }

    [Fact]
    public async Task Accepting_an_offer_whose_sender_is_offline_keeps_the_offer_answerable()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "offline.png");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);

        await a.StopAsync();
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(a.Self.NodeId) is null));

        Assert.Equal(TransferStartOutcome.SenderOffline, await b.Transfers.AcceptAsync(offer.TransferId));
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Offered);
    }

    [Fact]
    public async Task An_offer_left_over_by_a_restart_is_answerable_again()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "left-over.png");
        await CreateFileAsync(source, 256);
        var offer = await OfferAsync(a, b, source);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Offered);
        var bobDirectory = b.Options.DataDirectory;
        await b.DisposeAsync();

        var reopened = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), [a], dataDir: bobDirectory);
        await WaitForEachOtherAsync(reopened, a);
        var saved = Assert.Single(await reopened.GetTransfersAsync(a.Self.NodeId));
        // The offer was saved with its files, so the restart restores it answerable instead of
        // closing the card: Accept starts the download and both sides end at "completed".
        Assert.False(TransferStates.IsClosed(saved.State));

        Assert.Equal(TransferStartOutcome.Started, await reopened.Transfers.AcceptAsync(offer.TransferId));
        await AssertStoredStateAsync(reopened, a.Self.NodeId, offer.TransferId, "completed");
        await AssertStoredStateAsync(a, reopened.Self.NodeId, offer.TransferId, "completed");
    }

    [Fact]
    public async Task A_completed_sent_transfer_stays_completed_after_a_restart()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "kept.png");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);
        var done = await FinishAsync(b, offer);
        Assert.Equal(TransferStates.Completed, done.State);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Completed);

        var aliceDirectory = a.Options.DataDirectory;
        await a.DisposeAsync();

        var reopened = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), dataDir: aliceDirectory);
        var saved = Assert.Single(await reopened.GetTransfersAsync(b.Self.NodeId));
        Assert.Equal(TransferStates.Completed, TransferStates.AfterRestart(saved.State, isIncoming: false));
    }

    [Theory]
    [InlineData(TransferStates.Offered, true, TransferStates.Gone)]
    [InlineData(TransferStates.Offered, false, TransferStates.Gone)]
    [InlineData(TransferStates.Accepted, true, TransferStates.Interrupted)]
    [InlineData(TransferStates.Downloading, true, TransferStates.Interrupted)]
    [InlineData(TransferStates.Accepted, false, TransferStates.Unknown)]
    [InlineData(TransferStates.Downloading, false, TransferStates.Unknown)]
    [InlineData(TransferStates.Completed, true, TransferStates.Completed)]
    [InlineData(TransferStates.Declined, false, TransferStates.Declined)]
    [InlineData(TransferStates.Failed, true, TransferStates.Failed)]
    public void A_saved_row_shows_a_state_no_button_can_continue(string saved, bool incoming, string expected)
    {
        var shown = TransferStates.AfterRestart(saved, incoming);

        Assert.Equal(expected, shown);
        if (saved is TransferStates.Offered or TransferStates.Accepted or TransferStates.Downloading)
            Assert.True(TransferStates.IsClosed(shown));
    }

    [Fact]
    public async Task A_status_reported_by_another_peer_is_ignored()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "wrong-peer.png");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);

        var reports = new System.Collections.Concurrent.ConcurrentQueue<TransferProgress>();
        a.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId)
                reports.Enqueue(progress);
        };

        // The hub hands the sender every status frame it receives; only the peer that holds the
        // offer may move the card.
        a.Events.RaiseTransferStatus(new Hubs.TransferStatus
        {
            TransferId = offer.TransferId,
            FromNodeId = Guid.NewGuid().ToString("N"),
            State = TransferStates.Completed,
            FileName = "wrong.png"
        });
        await Task.Delay(300);

        Assert.Empty(reports);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Offered);
    }

    [Fact]
    public async Task A_failed_download_that_is_resumed_moves_the_sender_to_completed()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "resume-after-failure.bin");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var states = new System.Collections.Concurrent.ConcurrentQueue<string>();
        a.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId)
                states.Enqueue(progress.State);
        };

        void Report(string state) => a.Events.RaiseTransferStatus(new Hubs.TransferStatus
        {
            TransferId = offer.TransferId,
            FromNodeId = b.Self.NodeId,
            State = state,
            FileName = offer.Title
        });

        Report(TransferStates.Failed);
        Assert.True(await TestCluster.WaitUntilAsync(() => states.Contains(TransferStates.Failed)));
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Failed);

        Report(TransferStates.Downloading);
        Assert.True(await TestCluster.WaitUntilAsync(() => states.Contains(TransferStates.Downloading)));

        Report(TransferStates.Completed);
        Assert.True(await TestCluster.WaitUntilAsync(() => states.Contains(TransferStates.Completed)));
        Assert.Equal(TransferStates.Completed, states.Last());
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Completed);
    }

    // ---- A source file that moved, vanished or changed after the offer ----------------------

    /// <summary>Waits for the next report on <paramref name="a"/> for this transfer whose error matches.</summary>
    private static async Task<string> WaitForErrorAsync(Hosting.MessengerNode a, Guid transferId, string expected)
    {
        string? seen = null;
        EventHandler<TransferProgress> handler = (_, p) =>
        {
            if (p.TransferId == transferId && p.Error is not null)
                seen = p.Error;
        };
        a.Transfers.ProgressChanged += handler;
        try
        {
            Assert.True(await TestCluster.WaitUntilAsync(() => seen == expected, 20000),
                $"the sender never reported '{expected}'; last error was '{seen}'");
            return seen!;
        }
        finally
        {
            a.Transfers.ProgressChanged -= handler;
        }
    }

    [Fact]
    public async Task A_deleted_source_file_is_reported_on_both_sides_with_one_sentence()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "gone.txt");
        await CreateFileAsync(source, 4096);
        var offer = await OfferAsync(a, b, source);

        File.Delete(source);

        var senderSaw = WaitForErrorAsync(a, offer.TransferId, "File was moved or deleted");
        var receiverSaw = await FinishAsync(b, offer);

        Assert.Equal(TransferStates.Failed, receiverSaw.State);
        Assert.Equal("File was moved or deleted", receiverSaw.Error);
        Assert.Equal("File was moved or deleted", await senderSaw);
    }

    [Fact]
    public async Task A_source_file_changed_after_the_offer_is_reported_as_changed()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "edited.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        // Appending changes the size, which every file system reports exactly.
        await using (var stream = new FileStream(source, FileMode.Append, FileAccess.Write))
            await stream.WriteAsync(new byte[64]);

        var senderSaw = WaitForErrorAsync(a, offer.TransferId, "File was changed after it was sent");
        var receiverSaw = await FinishAsync(b, offer);

        Assert.Equal(TransferStates.Failed, receiverSaw.State);
        Assert.Equal("File was changed after it was sent", receiverSaw.Error);
        Assert.Equal("File was changed after it was sent", await senderSaw);
    }

    [Fact]
    public async Task A_deleted_file_in_a_sent_folder_is_named_by_its_relative_path()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var folder = Path.Combine(cluster.Root, "src", "Album");
        Directory.CreateDirectory(folder);
        await CreateFileAsync(Path.Combine(folder, "first.txt"), 256);
        await CreateFileAsync(Path.Combine(folder, "second.txt"), 256);
        var offer = await OfferAsync(a, b, folder);

        var removed = offer.Files.First(file => file.RelativePath.EndsWith("first.txt", StringComparison.Ordinal));
        File.Delete(Path.Combine(folder, "first.txt"));
        var expected = removed.RelativePath + ": File was moved or deleted";

        var receiverSaw = await FinishAsync(b, offer);

        Assert.Equal(TransferStates.Failed, receiverSaw.State);
        // A relative path such as Album/first.txt, never the sender's whole disk path.
        Assert.Equal(expected, receiverSaw.Error);
        Assert.DoesNotContain(cluster.Root, receiverSaw.Error);
    }

    [Fact]
    public async Task A_changed_file_in_a_sent_folder_is_named_by_its_relative_path()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var folder = Path.Combine(cluster.Root, "src", "Album");
        Directory.CreateDirectory(folder);
        await CreateFileAsync(Path.Combine(folder, "only.txt"), 200);
        var offer = await OfferAsync(a, b, folder);

        var edited = Assert.Single(offer.Files);
        await using (var stream = new FileStream(Path.Combine(folder, "only.txt"), FileMode.Append, FileAccess.Write))
            await stream.WriteAsync(new byte[32]);

        var receiverSaw = await FinishAsync(b, offer);

        Assert.Equal(TransferStates.Failed, receiverSaw.State);
        Assert.Equal($"{edited.RelativePath}: File was changed after it was sent", receiverSaw.Error);
    }

    [Fact]
    public async Task The_serve_response_carries_the_reason_and_never_the_senders_path()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var source = Path.Combine(cluster.Root, "src", "secret-folder", "report.txt");
        await CreateFileAsync(source, 700);
        var offer = await OfferAsync(a, b, source);
        var entry = Assert.Single(offer.Files);

        File.Delete(source);

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = Uri.EscapeDataString(a.Authenticator.BuildDownloadSignature(b.Self.NodeId, timestamp));
        var url = $"http://127.0.0.1:{a.Options.HubPort}/files/{offer.TransferId}/{entry.FileId}" +
                  $"?token={Uri.EscapeDataString(entry.AccessToken)}&nodeId={b.Self.NodeId}" +
                  $"&ts={timestamp}&sig={signature}";

        using var http = new HttpClient();
        using var response = await http.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("file-deleted", Assert.Single(response.Headers.GetValues(SourceFileProblems.HeaderName)));
        Assert.DoesNotContain(cluster.Root, body);
        Assert.DoesNotContain("secret-folder", body);
        Assert.Empty(body);
    }

    [Fact]
    public async Task A_finished_file_is_reported_as_downloading_and_completed_arrives_once_at_the_end()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "one.txt");
        var second = Path.Combine(cluster.Root, "src", "two.txt");
        var third = Path.Combine(cluster.Root, "src", "three.txt");
        await CreateFileAsync(first, 1024);
        await CreateFileAsync(second, 2048);
        await CreateFileAsync(third, 4096);
        var offer = await OfferAsync(a, b, first, second, third);

        var reports = new System.Collections.Concurrent.ConcurrentQueue<TransferProgress>();
        a.Transfers.ProgressChanged += (_, progress) =>
        {
            if (progress.TransferId == offer.TransferId)
                reports.Enqueue(progress);
        };

        var done = await FinishAsync(b, offer);
        Assert.Equal(TransferStates.Completed, done.State);
        Assert.True(await TestCluster.WaitUntilAsync(() => reports.Any(r =>
            r.State == TransferStates.Completed && r.FileName == offer.Title)));

        var all = reports.ToArray();
        // One report per file carries the file name; none of them may claim the whole transfer is
        // done, or the sender closes the card after the first file and drops everything after it.
        Assert.DoesNotContain(all, r => r.State == TransferStates.Completed && r.FileName != offer.Title);
        Assert.Single(all, r => r.State == TransferStates.Completed);
        Assert.Equal(TransferStates.Completed, all[^1].State);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Completed);
    }

    [Fact]
    public async Task A_failure_in_a_later_file_reaches_the_sender()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "first.txt");
        var second = Path.Combine(cluster.Root, "src", "second.txt");
        await CreateFileAsync(first, 1024);
        await CreateFileAsync(second, 2048);
        var offer = await OfferAsync(a, b, first, second);
        // The second source disappears between the offer and the download.
        File.Delete(second);

        var result = await FinishAsync(b, offer);

        Assert.Equal(TransferStates.Failed, result.State);
        Assert.Contains("deleted", result.Error);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Failed);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Failed);
    }

    [Fact]
    public async Task The_sender_stores_the_source_write_time_in_unix_milliseconds()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "stamped.txt");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);

        using var store = new NodeStore(a);
        TransferFileRecord? entry = null;
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (entry = (await store.FilesAsync(offer.TransferId)).SingleOrDefault()) is not null));
        // Whole seconds are the rule for the write time (filesystems disagree below them), but the
        // column is Unix milliseconds, not clock ticks.
        var expected = new DateTimeOffset(File.GetLastWriteTimeUtc(source)).ToUnixTimeMilliseconds() / 1000 * 1000;

        Assert.Equal(expected, entry.LastWriteUnixMs);
        Assert.InRange(entry.LastWriteUnixMs!.Value, 1_500_000_000_000, 3_000_000_000_000);
    }

    [Fact]
    public async Task The_first_file_of_a_multi_file_transfer_leaves_the_receiver_downloading_with_tokens()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "part1.txt");
        var middle = Path.Combine(cluster.Root, "src", "part2.txt");
        var last = Path.Combine(cluster.Root, "src", "part3.txt");
        await CreateFileAsync(first, 1024);
        await CreateFileAsync(middle, 1024 * 1024);
        await CreateFileAsync(last, 1024);
        var offer = await OfferAsync(a, b, first, middle, last);

        var transferId = offer.TransferId;
        var firstFileDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        // Reports are raised on the download's own thread, so holding the first report of the second
        // file keeps the transfer between its first and last file while the database is read.
        EventHandler<TransferProgress> hold = (_, progress) =>
        {
            if (progress.TransferId != transferId || progress.FileName != "part2.txt")
                return;
            firstFileDone.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        b.Transfers.ProgressChanged += hold;
        try
        {
            Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(transferId));
            await firstFileDone.Task.WaitAsync(TimeSpan.FromSeconds(30));

            // The broken order reported the first file as "completed", which closed the card and
            // dropped the tokens.
            await AssertStoredStateAsync(b, a.Self.NodeId, transferId, TransferStates.Downloading);
            using var store = new NodeStore(b);
            Assert.All(await store.FilesAsync(transferId), f => Assert.NotNull(f.AccessToken));
        }
        finally
        {
            b.Transfers.ProgressChanged -= hold;
            release.Set();
        }
        await AssertStoredStateAsync(b, a.Self.NodeId, transferId, TransferStates.Completed);
    }

    [Fact]
    public async Task A_multi_file_transfer_interrupted_by_a_receiver_restart_resumes()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "part1.txt");
        var second = Path.Combine(cluster.Root, "src", "part2.txt");
        var third = Path.Combine(cluster.Root, "src", "part3.txt");
        await CreateFileAsync(first, 1024);
        await CreateFileAsync(second, 2048);
        await CreateFileAsync(third, 4096);
        var offer = await OfferAsync(a, b, first, second, third);

        // A hard kill leaves the receiver's row at "downloading" with the first file finished; a
        // clean stop would report a cancel, so the row is written the way a crash leaves it.
        var bobDirectory = b.Options.DataDirectory;
        await b.DisposeAsync();
        using var store = new NodeStore(b, bobDirectory);
        var row = (await store.Store.GetAsync(offer.TransferId))!;
        row.State = TransferStates.Downloading;
        row.BytesTransferred = 1024;
        await store.Store.SaveAsync(row);

        var reopened = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            peers: [a], dataDir: bobDirectory);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));
        await WaitForEachOtherAsync(reopened, a);

        var restored = (await store.Store.GetAsync(offer.TransferId))!;
        Assert.Equal(TransferStates.Failed, restored.State);
        Assert.Equal("Interrupted by a restart", restored.Error);
        // The tokens must survive: without them the resumed download is refused after a restart.
        Assert.All(await store.FilesAsync(offer.TransferId), f => Assert.NotNull(f.AccessToken));

        Assert.Equal(TransferStartOutcome.Started, await reopened.Transfers.ResumeAsync(offer.TransferId));
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            reopened.GetTransfersAsync(a.Self.NodeId).Result.SingleOrDefault()?.State == TransferStates.Completed, 15000));
        await AssertStoredStateAsync(a, reopened.Self.NodeId, offer.TransferId, TransferStates.Completed);
        foreach (var name in new[] { "part1.txt", "part2.txt", "part3.txt" })
            Assert.True(Directory.EnumerateFiles(reopened.Options.DownloadDirectory, name,
                SearchOption.AllDirectories).Any(), name);
    }

    /// <summary>The node's own database, read and written the way a restart does.</summary>
    private sealed class NodeStore : IDisposable
    {
        private readonly Microsoft.EntityFrameworkCore.IDbContextFactory<MessengerDbContext> _factory;

        public NodeStore(Hosting.MessengerNode node, string? dataDirectory = null)
        {
            var path = Path.Combine(dataDirectory ?? node.Options.DataDirectory, LocalStoreNotice.FileName);
            var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<MessengerDbContext>()
                .UseSqlite($"Data Source={path}").Options;
            _factory = new Factory(options);
            Store = new EfTransferStore(_factory);
        }

        public EfTransferStore Store { get; }

        public async Task<TransferFileRecord[]> FilesAsync(Guid transferId)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Files.AsNoTracking().Where(f => f.TransferId == transferId)
                .OrderBy(f => f.Position).ToArrayAsync();
        }

        public void Dispose() => SqliteConnection.ClearAllPools();

        private sealed class Factory(Microsoft.EntityFrameworkCore.DbContextOptions<MessengerDbContext> options)
            : Microsoft.EntityFrameworkCore.IDbContextFactory<MessengerDbContext>
        {
            public MessengerDbContext CreateDbContext() => new(options);
            public Task<MessengerDbContext> CreateDbContextAsync(CancellationToken ct = default) =>
                Task.FromResult(CreateDbContext());
        }
    }

    /// <summary>Stops a node the way closing the app does and opens it again over the same data folder.</summary>
    private static async Task<Hosting.MessengerNode> RestartAsync(TestCluster cluster, Hosting.MessengerNode node,
        string name, Hosting.MessengerNode peer, TimeProvider? timeProvider = null)
    {
        var dataDirectory = node.Options.DataDirectory;
        await node.DisposeAsync();
        var reopened = await cluster.AddNodeAsync(name, TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), [peer], dataDir: dataDirectory, timeProvider: timeProvider);
        await WaitForEachOtherAsync(reopened, peer);
        return reopened;
    }

    /// <summary>
    /// Waits until both nodes know each other at their current ports. Discovery runs on its own
    /// timer, so right after a restart the other side still counts as offline.
    /// </summary>
    private static async Task WaitForEachOtherAsync(Hosting.MessengerNode one, Hosting.MessengerNode other)
    {
        TestCluster.AnnounceTo(one, other);
        TestCluster.AnnounceTo(other, one);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
                one.Peers.Find(other.Self.NodeId)?.HubPort == other.Options.HubPort &&
                other.Peers.Find(one.Self.NodeId)?.HubPort == one.Options.HubPort, 20000),
            "both sides must find each other at their current ports");
    }

    [Fact]
    public async Task A_restarted_sender_still_finishes_a_one_file_transfer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "one.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var reopened = await RestartAsync(cluster, a, "Alice", b);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));

        var done = await FinishAsync(b, offer);

        Assert.Equal(TransferStates.Completed, done.State);
        await AssertStoredStateAsync(reopened, b.Self.NodeId, offer.TransferId, TransferStates.Completed);
        Assert.Equal(await File.ReadAllBytesAsync(source),
            await File.ReadAllBytesAsync(Destination(b, "Alice", "one.txt")));
    }

    [Fact]
    public async Task A_restarted_receiver_still_finishes_a_multi_file_transfer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "a.txt");
        var second = Path.Combine(cluster.Root, "src", "b.txt");
        await CreateFileAsync(first, 1024);
        await CreateFileAsync(second, 2048);
        var offer = await OfferAsync(a, b, first, second);

        var reopened = await RestartAsync(cluster, b, "Bob", a);
        await WaitForEachOtherAsync(reopened, a);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));

        var done = await FinishAsync(reopened, offer);

        Assert.Equal(TransferStates.Completed, done.State);
        await AssertStoredStateAsync(a, reopened.Self.NodeId, offer.TransferId, TransferStates.Completed);
        Assert.True(File.Exists(Destination(reopened, "Alice", "a.txt")));
        Assert.True(File.Exists(Destination(reopened, "Alice", "b.txt")));
    }

    [Fact]
    public async Task Both_restarted_sides_still_finish_a_folder_transfer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var folder = Path.Combine(cluster.Root, "src", "bundle");
        await CreateFileAsync(Path.Combine(folder, "one.txt"), 512);
        await CreateFileAsync(Path.Combine(folder, "deep", "two.txt"), 1024);
        var offer = await OfferAsync(a, b, folder);

        var aliceDirectory = a.Options.DataDirectory;
        var bobDirectory = b.Options.DataDirectory;
        await a.DisposeAsync();
        await b.DisposeAsync();
        var reopenedAlice = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), [], dataDir: aliceDirectory);
        var reopenedBob = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), [reopenedAlice], dataDir: bobDirectory);
        await WaitForEachOtherAsync(reopenedAlice, reopenedBob);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            reopenedAlice.IsTransferHeld(offer.TransferId) && reopenedBob.IsTransferHeld(offer.TransferId)));

        var done = await FinishAsync(reopenedBob, offer);

        Assert.Equal(TransferStates.Completed, done.State);
        await AssertStoredStateAsync(reopenedAlice, reopenedBob.Self.NodeId, offer.TransferId, TransferStates.Completed);
        Assert.True(Directory.EnumerateFiles(reopenedBob.Options.DownloadDirectory, "two.txt",
            SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task A_restarted_receiver_can_still_reject_an_offer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "take-or-leave.txt");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);

        var reopened = await RestartAsync(cluster, b, "Bob", a);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));

        await reopened.Transfers.RejectAsync(offer.TransferId);

        await AssertStoredStateAsync(reopened, a.Self.NodeId, offer.TransferId, TransferStates.Declined);
        await AssertStoredStateAsync(a, reopened.Self.NodeId, offer.TransferId, TransferStates.Declined);
    }

    [Fact]
    public async Task A_restarted_sender_can_still_cancel_an_offer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "withdrawn.txt");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);

        var reopened = await RestartAsync(cluster, a, "Alice", b);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));

        await reopened.Transfers.CancelOutgoingAsync(offer.TransferId);

        await AssertStoredStateAsync(reopened, b.Self.NodeId, offer.TransferId, TransferStates.Cancelled);
        await AssertStoredStateAsync(b, reopened.Self.NodeId, offer.TransferId, TransferStates.CancelledBySender);
    }

    [Fact]
    public async Task A_transfer_resumes_after_the_sender_restarted()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "sent1.txt");
        var second = Path.Combine(cluster.Root, "src", "sent2.bin");
        await CreateFileAsync(first, 1024);
        await CreateFileAsync(second, 256 * 1024);
        var offer = await OfferAsync(a, b, first, second);
        // The second source vanishes during the transfer, so it fails on both sides.
        var bytes = await File.ReadAllBytesAsync(second);
        var writtenTicks = new FileInfo(second).LastWriteTimeUtc.Ticks;
        writtenTicks -= writtenTicks % TimeSpan.TicksPerSecond;
        File.Delete(second);

        var failed = await FinishAsync(b, offer);
        Assert.Equal(TransferStates.Failed, failed.State);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Failed);

        var reopened = await RestartAsync(cluster, a, "Alice", b);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));
        // The file came back exactly as it was offered: same bytes, same whole-second write time.
        await File.WriteAllBytesAsync(second, bytes);
        File.SetLastWriteTimeUtc(second, new DateTime(writtenTicks, DateTimeKind.Utc));

        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.ResumeAsync(offer.TransferId));

        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b.GetTransfersAsync(a.Self.NodeId)).SingleOrDefault()?.State == TransferStates.Completed, 20000));
        await AssertStoredStateAsync(reopened, b.Self.NodeId, offer.TransferId, TransferStates.Completed);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Destination(b, "Alice", "sent2.bin")));
    }

    [Fact]
    public async Task Resuming_skips_a_finished_file_and_does_not_prompt_about_a_conflict()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "finished.txt");
        var second = Path.Combine(cluster.Root, "src", "unfinished.bin");
        await CreateFileAsync(first, 1024);
        var secondBytes = await CreateFileAsync(second, 256 * 1024);
        var offer = await OfferAsync(a, b, first, second);
        var secondTicks = new FileInfo(second).LastWriteTimeUtc.Ticks;
        secondTicks -= secondTicks % TimeSpan.TicksPerSecond;
        var secondRaw = await File.ReadAllBytesAsync(second);
        File.Delete(second);

        var failed = await FinishAsync(b, offer);
        Assert.Equal(TransferStates.Failed, failed.State);
        var firstPath = Destination(b, "Alice", "finished.txt");
        Assert.True(File.Exists(firstPath));
        var firstBytes = await File.ReadAllBytesAsync(firstPath);
        var conflicts = 0;
        b.Transfers.ConflictResolver = (_, _) =>
        {
            conflicts++;
            return Task.FromResult(new NameConflictDecision(NameConflictAction.KeepBoth));
        };

        var reopened = await RestartAsync(cluster, b, "Bob", a);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));
        reopened.Transfers.ConflictResolver = (_, _) =>
        {
            conflicts++;
            return Task.FromResult(new NameConflictDecision(NameConflictAction.KeepBoth));
        };
        await File.WriteAllBytesAsync(second, secondRaw);
        File.SetLastWriteTimeUtc(second, new DateTime(secondTicks, DateTimeKind.Utc));

        Assert.Equal(TransferStartOutcome.Started, await reopened.Transfers.ResumeAsync(offer.TransferId));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await reopened.GetTransfersAsync(a.Self.NodeId)).SingleOrDefault()?.State == TransferStates.Completed, 20000));

        Assert.Equal(0, conflicts);
        Assert.Equal(firstBytes, await File.ReadAllBytesAsync(firstPath));
        Assert.Equal(secondRaw, await File.ReadAllBytesAsync(Destination(reopened, "Alice", "unfinished.bin")));
        Assert.False(File.Exists(Destination(reopened, "Alice", "finished (1).txt")));
        await AssertStoredStateAsync(a, reopened.Self.NodeId, offer.TransferId, TransferStates.Completed);
    }

    [Fact]
    public async Task A_finished_file_missing_from_disk_is_downloaded_again_to_its_saved_path_the_next_day()
    {
        await using var cluster = new TestCluster();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock);
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock);
        await WaitForEachOtherAsync(a, b);
        var first = Path.Combine(cluster.Root, "src", "day1.txt");
        var second = Path.Combine(cluster.Root, "src", "day1-later.bin");
        var firstHash = await CreateFileAsync(first, 2048);
        var firstSource = await File.ReadAllBytesAsync(first);
        var secondBytes = await CreateFileAsync(second, 256 * 1024);
        var offer = await OfferAsync(a, b, first, second);
        var secondRaw = await File.ReadAllBytesAsync(second);
        var secondTicks = new FileInfo(second).LastWriteTimeUtc.Ticks;
        secondTicks -= secondTicks % TimeSpan.TicksPerSecond;
        File.Delete(second);

        var failed = await FinishAsync(b, offer);
        Assert.Equal(TransferStates.Failed, failed.State);
        var firstPath = Destination(b, "Alice", "day1.txt");
        Assert.Equal(firstHash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(firstPath))).ToLowerInvariant());
        File.Delete(firstPath);
        clock.Advance(TimeSpan.FromDays(1));

        var reopened = await RestartAsync(cluster, b, "Bob", a, clock);
        await WaitForEachOtherAsync(reopened, a);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));
        await File.WriteAllBytesAsync(second, secondRaw);
        File.SetLastWriteTimeUtc(second, new DateTime(secondTicks, DateTimeKind.Utc));

        Assert.Equal(TransferStartOutcome.Started, await reopened.Transfers.ResumeAsync(offer.TransferId));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await reopened.GetTransfersAsync(a.Self.NodeId)).SingleOrDefault()?.State == TransferStates.Completed, 20000));

        Assert.True(File.Exists(firstPath), "the saved target from the first day is reused");
        Assert.Equal(firstHash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(firstPath))).ToLowerInvariant());
        Assert.Equal(secondRaw, await File.ReadAllBytesAsync(Path.Combine(
            reopened.Options.DownloadDirectory, "Alice", "2026-12-15", "day1-later.bin")));
        Assert.False(Directory.Exists(Path.Combine(reopened.Options.DownloadDirectory, "Alice",
            "2026-12-16")), "a resume must not move files to another day's folder");
    }

    [Fact]
    public async Task Quitting_during_a_download_does_not_report_a_receiver_cancel_and_keeps_downloading()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "quitting.bin");
        await CreateFileAsync(source, 8 * 1024 * 1024);
        var offer = await OfferAsync(a, b, source);
        var senderStates = new System.Collections.Concurrent.ConcurrentQueue<string>();
        a.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                senderStates.Enqueue(p.State);
        };

        using var release = new ManualResetEventSlim(false);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposing = 0;
        Task? disposeTask = null;
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId != offer.TransferId || p.State != "downloading" || p.BytesTransferred <= 0)
                return;
            if (Interlocked.Exchange(ref disposing, 1) != 0)
                return;
            disposeTask = Task.Run(async () =>
            {
                try
                {
                    var store = new NodeStore(b);
                    Assert.True(await TestCluster.WaitUntilAsync(async () =>
                        (await store.FilesAsync(offer.TransferId)).Any(f => f.LocalPath is not null)));
                    Assert.True(await TestCluster.WaitUntilAsync(async () =>
                        (await b.GetTransfersAsync(a.Self.NodeId)).SingleOrDefault()?.State == TransferStates.Downloading));
                    blocked.TrySetResult();
                    await b.DisposeAsync();
                }
                finally
                {
                    release.Set();
                }
            });
            release.Wait(TimeSpan.FromSeconds(30));
        };

        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.AcceptAsync(offer.TransferId));
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await disposeTask!.WaitAsync(TimeSpan.FromSeconds(30));

        var reopened = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            [a], dataDir: b.Options.DataDirectory);
        await WaitForEachOtherAsync(reopened, a);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));
        var restored = Assert.Single(await reopened.GetTransfersAsync(a.Self.NodeId));
        Assert.Equal(TransferStates.Failed, restored.State);
        Assert.Contains("Interrupted by a restart", restored.Error);
        Assert.DoesNotContain(TransferStates.CancelledByReceiver, senderStates);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await a.GetTransfersAsync(reopened.Self.NodeId)).Single().State != TransferStates.CancelledByReceiver));
        var stored = new NodeStore(reopened);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await stored.FilesAsync(offer.TransferId)).Single().LocalPath is not null));

        Assert.Equal(TransferStartOutcome.Started, await reopened.Transfers.ResumeAsync(offer.TransferId));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await reopened.GetTransfersAsync(a.Self.NodeId)).SingleOrDefault()?.State == TransferStates.Completed, 30000));
        await AssertStoredStateAsync(a, reopened.Self.NodeId, offer.TransferId, TransferStates.Completed);
        Assert.Equal(await File.ReadAllBytesAsync(source),
            await File.ReadAllBytesAsync(Destination(reopened, "Alice", "quitting.bin")));
    }

    [Fact]
    public async Task An_undelivered_offer_survives_restart_and_retry_reuses_its_id_with_a_new_lifetime()
    {
        await using var cluster = new TestCluster();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock);
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a],
            timeProvider: clock);
        await WaitForEachOtherAsync(a, b);
        var source = Path.Combine(cluster.Root, "src", "later.txt");
        await CreateFileAsync(source, 2048);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var sourceTicks = new FileInfo(source).LastWriteTimeUtc.Ticks;
        var bPeer = a.Peers.Find(b.Self.NodeId)!;
        var bId = b.Self.NodeId;
        var bDir = b.Options.DataDirectory;
        var aDir = a.Options.DataDirectory;
        await b.DisposeAsync();

        var offer = await a.Transfers.SendFilesAsync(bPeer, [source]);
        Assert.NotNull(offer);
        await AssertStoredStateAsync(a, bId, offer.TransferId, TransferStates.Undelivered);
        var undelivered = Assert.Single(await a.GetTransfersAsync(bId));
        Assert.False(string.IsNullOrEmpty(undelivered.Error));
        Assert.False(TransferStates.IsClosed(undelivered.State));

        clock.Advance(TimeSpan.FromHours(25));
        await a.DisposeAsync();
        var a2 = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            dataDir: aDir, timeProvider: clock);
        var restored = Assert.Single(await a2.GetTransfersAsync(bId));
        Assert.Equal(offer.TransferId, restored.Id);
        Assert.Equal(TransferStates.Undelivered, restored.State);

        var b2 = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a2],
            dataDir: bDir, timeProvider: clock);
        await WaitForEachOtherAsync(a2, b2);

        File.Delete(source);
        await a2.Transfers.RetryOfferAsync(offer.TransferId);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await a2.GetTransfersAsync(bId)).Single(r => r.Id == offer.TransferId).Error?.Contains("moved or deleted") == true));
        Assert.Equal(TransferStates.Undelivered, (await a2.GetTransfersAsync(bId)).Single(r => r.Id == offer.TransferId).State);

        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllBytesAsync(source, sourceBytes);
        File.SetLastWriteTimeUtc(source, new DateTime(sourceTicks, DateTimeKind.Utc));
        var retried = await a2.Transfers.RetryOfferAsync(offer.TransferId);
        Assert.NotNull(retried);
        Assert.Equal(offer.TransferId, retried.TransferId);
        Assert.True(retried.ExpiresUtc > clock.GetUtcNow() + TimeSpan.FromHours(23));

        Assert.Equal(TransferStartOutcome.Started, await b2.Transfers.AcceptAsync(offer.TransferId));
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await b2.GetTransfersAsync(a2.Self.NodeId)).SingleOrDefault(r => r.Id == offer.TransferId)?.State == TransferStates.Completed, 20000));
        await AssertStoredStateAsync(a2, bId, offer.TransferId, TransferStates.Completed);
    }

    [Fact]
    public async Task A_duplicate_offer_does_not_open_a_second_card_and_answers_with_the_current_state()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "dup.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);
        await b.Transfers.RejectAsync(offer.TransferId);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Declined);

        var before = (await b.GetTransfersAsync(a.Self.NodeId)).Count;
        var seen = new List<string>();
        b.Transfers.ProgressChanged += (_, p) =>
        {
            if (p.TransferId == offer.TransferId)
                lock (seen) seen.Add(p.State);
        };
        // The sender sends the same offer id again: no second card, no new unread item.
        var answers = new System.Collections.Concurrent.ConcurrentQueue<string>();
        a.Events.TransferStatusReceived += (_, status) =>
        {
            if (status.TransferId == offer.TransferId)
                answers.Enqueue(status.State);
        };
        b.Events.RaiseOffer(offer);
        Assert.True(await TestCluster.WaitUntilAsync(() => answers.Contains(TransferStates.Declined)),
            "the sender must be told how the offer ended");
        Assert.Equal(before, (await b.GetTransfersAsync(a.Self.NodeId)).Count);
        Assert.DoesNotContain("offered", seen);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Declined);
    }

    [Fact]
    public async Task A_decline_the_sender_missed_while_closed_reaches_it_when_it_is_back()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "missed-decline.txt");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Offered);
        var aliceDirectory = a.Options.DataDirectory;
        await a.DisposeAsync();
        Assert.True(await TestCluster.WaitUntilAsync(() => b.Peers.Find(offer.FromNodeId) is null));
        await b.Transfers.RejectAsync(offer.TransferId);

        var offers = 0;
        b.Transfers.OfferReceived += (_, _) => Interlocked.Increment(ref offers);
        var reopened = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), [b], dataDir: aliceDirectory);
        await WaitForEachOtherAsync(reopened, b);

        await AssertStoredStateAsync(reopened, b.Self.NodeId, offer.TransferId, TransferStates.Declined);
        await AssertStoredStateAsync(b, offer.FromNodeId, offer.TransferId, TransferStates.Declined);
        Assert.Equal(0, offers);
    }

    [Fact]
    public async Task A_completion_the_sender_missed_while_closed_reaches_it_when_it_is_back()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "missed-end.txt");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);
        Assert.Equal(TransferStates.Completed, (await FinishAsync(b, offer)).State);
        await AssertStoredStateAsync(a, b.Self.NodeId, offer.TransferId, TransferStates.Completed);

        // The row as it is when the sender went away before the last report arrived.
        var aliceDirectory = a.Options.DataDirectory;
        await a.DisposeAsync();
        using (var store = new NodeStore(a, aliceDirectory))
        {
            var row = (await store.Store.GetAsync(offer.TransferId))!;
            row.State = TransferStates.Downloading;
            await store.Store.SaveAsync(row);
        }

        var reopened = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), [b], dataDir: aliceDirectory);
        await WaitForEachOtherAsync(reopened, b);

        await AssertStoredStateAsync(reopened, b.Self.NodeId, offer.TransferId, TransferStates.Completed);
        Assert.Single(await b.GetTransfersAsync(offer.FromNodeId));
    }

    [Fact]
    public async Task A_cancel_the_receiver_missed_is_sent_again_also_after_the_sender_restarted()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "missed-cancel.txt");
        await CreateFileAsync(source, 512);
        var offer = await OfferAsync(a, b, source);
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Offered);
        var bobId = b.Self.NodeId;
        var bobDirectory = b.Options.DataDirectory;
        var aliceDirectory = a.Options.DataDirectory;
        await b.DisposeAsync();
        Assert.True(await TestCluster.WaitUntilAsync(() => a.Peers.Find(bobId) is null));
        await a.Transfers.CancelOutgoingAsync(offer.TransferId);
        await AssertStoredStateAsync(a, bobId, offer.TransferId, TransferStates.Cancelled);
        await a.DisposeAsync();

        var alice = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), dataDir: aliceDirectory);
        var bob = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(),
            TestCluster.NextDiscoveryPort(), [alice], dataDir: bobDirectory);
        await WaitForEachOtherAsync(alice, bob);

        await AssertStoredStateAsync(bob, alice.Self.NodeId, offer.TransferId, TransferStates.CancelledBySender);
        await AssertStoredStateAsync(alice, bobId, offer.TransferId, TransferStates.Cancelled);
        // Delivered, so it is not sent at every later start.
        using var sent = new NodeStore(alice);
        Assert.True(await TestCluster.WaitUntilAsync(async () =>
            (await sent.FilesAsync(offer.TransferId)).All(f => f.AccessToken is null)));
    }

    [Fact]
    public async Task A_resume_never_overwrites_a_file_that_took_the_name_in_the_meantime()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var first = Path.Combine(cluster.Root, "src", "kept1.txt");
        var second = Path.Combine(cluster.Root, "src", "kept2.txt");
        await CreateFileAsync(first, 1024);
        await CreateFileAsync(second, 2048);
        var offer = await OfferAsync(a, b, first, second);
        var restore = TakeAway(second);
        Assert.Equal(TransferStates.Failed, (await FinishAsync(b, offer)).State);

        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Failed);

        var taken = Destination(b, "Alice", "kept2.txt");
        await File.WriteAllTextAsync(taken, "somebody else's file");
        var bytes = restore();
        Assert.Equal(TransferStartOutcome.Started, await b.Transfers.ResumeAsync(offer.TransferId));
        await AssertStoredStateAsync(b, a.Self.NodeId, offer.TransferId, TransferStates.Completed);

        Assert.Equal("somebody else's file", await File.ReadAllTextAsync(taken));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Destination(b, "Alice", "kept2 (1).txt")));
    }

    [Fact]
    public async Task A_folder_resumed_after_a_restart_stays_one_folder()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var folder = Path.Combine(cluster.Root, "src", "Album");
        foreach (var name in new[] { "one.txt", "two.txt", "three.txt" })
            await CreateFileAsync(Path.Combine(folder, name), 1024);
        var offer = await OfferAsync(a, b, folder);
        // The second file of the offer fails, so the third one was never started.
        var restore = TakeAway(Path.Combine(folder, Path.GetFileName(offer.Files[1].RelativePath)));
        Assert.Equal(TransferStates.Failed, (await FinishAsync(b, offer)).State);

        var reopened = await RestartAsync(cluster, b, "Bob", a);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));
        restore();
        Assert.Equal(TransferStartOutcome.Started, await reopened.Transfers.ResumeAsync(offer.TransferId));
        await AssertStoredStateAsync(reopened, a.Self.NodeId, offer.TransferId, TransferStates.Completed);

        var album = Assert.Single(Directory.GetDirectories(reopened.Options.DownloadDirectory, "Album*",
            SearchOption.AllDirectories));
        Assert.Equal(3, Directory.GetFiles(album).Length);
    }

    [Fact]
    public void A_repeated_offer_carries_only_the_lifetime_that_is_left()
    {
        var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(3600, FileTransferService.RemainingLifetimeSeconds(now.AddHours(1), now));
        Assert.Equal(0, FileTransferService.RemainingLifetimeSeconds(DateTimeOffset.MaxValue, now));
        Assert.Equal(1, FileTransferService.RemainingLifetimeSeconds(now.AddHours(-1), now));
    }

    /// <summary>Deletes a source file; the result puts it back exactly as it was offered.</summary>
    private static Func<byte[]> TakeAway(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var written = File.GetLastWriteTimeUtc(path);
        File.Delete(path);
        return () =>
        {
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, written);
            return bytes;
        };
    }

    [Theory]
    [InlineData(SourceFileProblem.Deleted)]
    [InlineData(SourceFileProblem.Changed)]
    public async Task A_source_that_changed_while_the_sender_was_closed_is_reported(SourceFileProblem problem)
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "while-closed.txt");
        await CreateFileAsync(source, 4096);
        var offer = await OfferAsync(a, b, source);

        var reopened = await RestartAsync(cluster, a, "Alice", b);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));
        if (problem == SourceFileProblem.Deleted)
            File.Delete(source);
        else
            await File.AppendAllTextAsync(source, "more");

        var expected = SourceFileProblems.Describe(problem);
        var senderSaw = WaitForErrorAsync(reopened, offer.TransferId, expected);
        var receiverSaw = await FinishAsync(b, offer);

        Assert.Equal(TransferStates.Failed, receiverSaw.State);
        Assert.Equal(expected, receiverSaw.Error);
        Assert.Equal(expected, await senderSaw);
    }

    [Fact]
    public async Task Another_peer_cannot_answer_cancel_or_download_a_restored_offer()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;
        var source = Path.Combine(cluster.Root, "src", "not-yours.txt");
        await CreateFileAsync(source, 1024);
        var offer = await OfferAsync(a, b, source);

        var reopened = await RestartAsync(cluster, b, "Bob", a);
        Assert.True(await TestCluster.WaitUntilAsync(() => reopened.IsTransferHeld(offer.TransferId)));

        var stranger = Guid.NewGuid().ToString("N");
        a.Events.RaiseAnswer(new FileOfferResponse(offer.TransferId, stranger, Accepted: true));
        a.Events.RaiseTransferCancelled(offer.TransferId, stranger);
        a.Events.RaiseTransferStatus(new TransferStatus
        {
            TransferId = offer.TransferId,
            FromNodeId = stranger,
            State = TransferStates.Completed,
            FileName = offer.Title
        });
        await Task.Delay(300);

        await AssertStoredStateAsync(a, reopened.Self.NodeId, offer.TransferId, TransferStates.Offered);
        await AssertStoredStateAsync(reopened, a.Self.NodeId, offer.TransferId, TransferStates.Offered);

        var entry = offer.Files.Single();
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = Uri.EscapeDataString(a.Authenticator.BuildDownloadSignature(stranger, ts));
        // Without the access token the file is not served to anyone, restored offer or not.
        var url = $"http://127.0.0.1:{a.Options.HubPort}/files/{offer.TransferId:N}/{entry.FileId}" +
                  $"?token=wrong-token&nodeId={stranger}&ts={ts}&sig={sig}";
        using var http = new HttpClient();
        using var response = await http.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_offer_never_carries_a_path_on_the_senders_disk()
    {
        var (cluster, a, b) = await PairAsync();
        await using var _ = cluster;

        var folder = Path.Combine(cluster.Root, "src", "Bundle");
        Directory.CreateDirectory(folder);
        await CreateFileAsync(Path.Combine(folder, "inner.txt"), 300);
        var offer = await OfferAsync(a, b, folder);

        var json = System.Text.Json.JsonSerializer.Serialize(offer);
        Assert.DoesNotContain(cluster.Root, json);
        Assert.Equal("Bundle/inner.txt", Assert.Single(offer.Files).RelativePath);
    }
}

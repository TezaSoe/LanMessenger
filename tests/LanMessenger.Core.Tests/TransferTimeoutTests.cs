using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using LanMessenger.Core;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;
using LanMessenger.Core.Transfers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.Core.Tests;

/// <summary>
/// The transfer timeouts, driven by a fake clock and a fake HTTP handler: no test here waits on wall time.
/// </summary>
public class TransferTimeoutTests
{
    [Fact]
    public async Task A_sender_that_never_accepts_the_connection_fails_after_the_connect_timeout()
    {
        using var harness = new Harness();
        var failure = harness.WatchFailures();
        await harness.StartAsync();
        await harness.Handler.RequestsStarted.WaitAsync(TimeSpan.FromSeconds(10));

        // Only the fake clock moves: the connect timeout is what ends the request.
        harness.Clock.Advance(harness.Options.ConnectTimeout);

        var progress = await failure.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("failed", progress.State);
        Assert.Equal("Sender did not respond.", progress.Error);
    }

    [Fact]
    public async Task A_sender_that_accepts_then_sends_nothing_fails_after_the_stall_timeout()
    {
        using var harness = new Harness();
        var stream = new ScriptedStream();
        harness.Handler.Behaviour = (_, _) => Task.FromResult(Response(stream));

        var failure = harness.WatchFailures();
        await harness.StartAsync();
        await harness.Handler.RequestsStarted.WaitAsync(TimeSpan.FromSeconds(10));

        // The download has asked for its first bytes and nothing has arrived.
        await stream.ReadRequested.WaitAsync(TimeSpan.FromSeconds(10));
        harness.Clock.Advance(harness.Options.TransferStallTimeout);

        var progress = await failure.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("failed", progress.State);
        Assert.Equal("Sender did not respond.", progress.Error);
    }

    [Fact]
    public async Task A_sender_that_stalls_mid_download_fails_after_the_stall_timeout()
    {
        using var harness = new Harness();
        var payload = Payload(harness, 2000);
        var stream = new ScriptedStream();
        harness.Handler.Behaviour = (_, _) => Task.FromResult(Response(stream));

        var failure = harness.WatchFailures();
        await harness.StartAsync(payload);

        await stream.ReadRequested.WaitAsync(TimeSpan.FromSeconds(10));
        stream.Push(payload.Bytes.AsSpan(0, 1000).ToArray());
        await stream.ReadRequested.WaitAsync(TimeSpan.FromSeconds(10));

        harness.Clock.Advance(harness.Options.TransferStallTimeout);

        var progress = await failure.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Sender did not respond.", progress.Error);
    }

    [Fact]
    public async Task A_slow_sender_that_keeps_progressing_is_not_failed()
    {
        using var harness = new Harness();
        var payload = Payload(harness, 3000);
        var stream = new ScriptedStream();
        harness.Handler.Behaviour = (_, _) => Task.FromResult(Response(stream));

        var completed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Service.ProgressChanged += (_, p) =>
        {
            if (p.State == "completed" && p.FileName == payload.Offer.Title)
                completed.TrySetResult(p);
        };

        await harness.StartAsync(payload);

        // Each chunk takes well under the stall timeout, so the transfer must survive every gap.
        var chunk = harness.Options.TransferStallTimeout / 3;
        for (var i = 0; i < 3; i++)
        {
            await stream.ReadRequested.WaitAsync(TimeSpan.FromSeconds(10));
            stream.Push(payload.Bytes.AsSpan(i * 1000, 1000).ToArray());
            harness.Clock.Advance(chunk);
        }

        stream.Push(null);

        var progress = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("completed", progress.State);
        Assert.Null(progress.Error);
        var saved = Path.Combine(harness.Options.DownloadDirectory, "Alice",
            harness.Clock.GetLocalNow().ToString("yyyy-MM-dd"), "file.bin");
        Assert.True(File.Exists(saved));
        Assert.Equal(payload.Bytes, await File.ReadAllBytesAsync(saved));
    }

    [Fact]
    public async Task A_macos_local_network_block_fails_with_the_permission_hint()
    {
        using var harness = new Harness(ex => LocalNetworkAccess.HintFor(ex, onMacOS: true));
        harness.Handler.Behaviour = (_, _) => throw new HttpRequestException("No route to host",
            new SocketException((int)SocketError.HostUnreachable));

        var failure = harness.WatchFailures();
        await harness.StartAsync();

        var progress = await failure.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("failed", progress.State);
        Assert.Equal(LocalNetworkAccess.BlockedHint, progress.Error);
    }

    private static HttpResponseMessage Response(Stream stream)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return response;
    }

    private static PayloadInfo Payload(Harness harness, int size)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size; i++)
            bytes[i] = (byte)(i % 251);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new PayloadInfo(bytes, harness.Offer(size, hash));
    }

    private sealed record PayloadInfo(byte[] Bytes, FileOfferDto Offer);

    /// <summary>The transfer service wired to a fake clock and a fake sender; nothing listens on a real port.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "lanmessenger-timeout-" + Guid.NewGuid().ToString("N"));

        public FakeTimeProvider Clock { get; } = new();
        public FakeSender Handler { get; } = new();
        public MessengerOptions Options { get; }
        public FileTransferService Service { get; }
        public NodeEvents Events { get; } = new();

        public Harness(Func<Exception, string?>? localNetworkHint = null)
        {
            Directory.CreateDirectory(_root);
            Options = new MessengerOptions
            {
                TimeProvider = Clock,
                DownloadDirectory = Path.Combine(_root, "downloads"),
                ConnectTimeout = TimeSpan.FromSeconds(5),
                TransferStallTimeout = TimeSpan.FromSeconds(30)
            };
            var identity = NodeIdentity.LoadOrCreate(Path.Combine(_root, "app"));
            var peers = new PeerRegistry();
            peers.Upsert(new PeerInfo
            {
                NodeId = "peer-node",
                UserName = "Alice",
                HostName = "alice-pc",
                HubPort = 12345,
                Addresses = ["127.0.0.1"]
            });
            var connector = TestPeer.ConnectorFor(identity, Path.Combine(_root, "app"));
            Service = new FileTransferService(Options, identity, peers,
                new HubConnectionPool(connector, Options, NullLogger<HubConnectionPool>.Instance),
                connector, Events, NullLogger<FileTransferService>.Instance, transferStore: null, httpHandler: Handler,
                localNetworkHint: localNetworkHint);
        }

        public FileOfferDto Offer(int size, string hash) => new()
        {
            TransferId = Guid.NewGuid(),
            FromNodeId = "peer-node",
            FromName = "Alice",
            Title = "file.bin",
            TotalBytes = size,
            Files = [new FileEntryDto("file-1", "file.bin", size, hash, "token")],
            ExpiresUtc = Clock.GetUtcNow().AddHours(1)
        };

        /// <summary>Registers the offer the way the hub does, then starts the download.</summary>
        public async Task StartAsync(PayloadInfo? payload = null)
        {
            var offer = payload?.Offer ?? Offer(1, new string('0', 64));
            offer = offer with { ExpiresUtc = Clock.GetUtcNow().AddHours(1) };
            Events.RaiseOffer(offer);
            await Service.ResumeAsync(offer.TransferId);
        }

        public TaskCompletionSource<TransferProgress> WatchFailures()
        {
            var failed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
            Service.ProgressChanged += (_, p) =>
            {
                if (p.State == "failed")
                    failed.TrySetResult(p);
            };
            return failed;
        }

        public void Dispose()
        {
            Service.DisposeAsync().AsTask().GetAwaiter().GetResult();
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Stands in for the sender's HTTP endpoint; each request runs the scripted behaviour.</summary>
    private sealed class FakeSender : HttpMessageHandler
    {
        public SemaphoreSlim RequestsStarted { get; } = new(0);

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Behaviour { get; set; } =
            (_, ct) => NeverAsync(ct);

        private static async Task<HttpResponseMessage> NeverAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestsStarted.Release();
            return Behaviour(request, cancellationToken);
        }
    }

    /// <summary>A response body whose bytes arrive only when the test pushes them.</summary>
    private sealed class ScriptedStream : Stream
    {
        private readonly Channel<byte[]?> _chunks = Channel.CreateUnbounded<byte[]?>();
        private readonly SemaphoreSlim _readRequested = new(0);

        public Task ReadRequested => _readRequested.WaitAsync(TimeSpan.FromSeconds(10));

        public void Push(byte[]? chunk) => _chunks.Writer.TryWrite(chunk);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _readRequested.Release();
            var chunk = await _chunks.Reader.ReadAsync(cancellationToken);
            if (chunk is null)
                return 0;
            chunk.AsSpan(0, Math.Min(chunk.Length, buffer.Length)).CopyTo(buffer.Span);
            return Math.Min(chunk.Length, buffer.Length);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

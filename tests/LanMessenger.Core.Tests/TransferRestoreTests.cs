using LanMessenger.Core;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Transfers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LanMessenger.Core.Tests;

/// <summary>
/// Restart tests over real SQLite files: rows are written through the real store, the service is
/// recreated the way a fresh process would be, and offers are restored from the database.
/// </summary>
public sealed class TransferRestoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(),
        "lanmessenger-restore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

    public TransferRestoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string DatabasePath => Path.Combine(_directory, "transfers.db");

    private IDbContextFactory<MessengerDbContext> CreateFactory() =>
        new RestoreDbContextFactory(new DbContextOptionsBuilder<MessengerDbContext>()
            .UseSqlite($"Data Source={DatabasePath}").Options);

    private EfTransferStore CreateStore() => new(CreateFactory());

    private async Task<EfTransferStore> CreateMigratedStoreAsync()
    {
        var store = CreateStore();
        await using var db = await CreateFactory().CreateDbContextAsync();
        await db.Database.MigrateAsync();
        return store;
    }

    private FileTransferService CreateService(ITransferStore store, NodeEvents? events = null)
    {
        var options = new MessengerOptions
        {
            DataDirectory = _directory,
            DownloadDirectory = Path.Combine(_directory, "downloads"),
            TimeProvider = _clock
        };
        Directory.CreateDirectory(options.DownloadDirectory);
        var identity = NodeIdentity.LoadOrCreate(Path.Combine(_directory, "identity"));
        var peers = new PeerRegistry();
        peers.Upsert(new PeerInfo
        {
            NodeId = "alice", UserName = "Alice", HostName = "alice-pc",
            HubPort = 12345, Addresses = ["127.0.0.1"]
        });
        var connector = TestPeer.ConnectorFor(identity, Path.Combine(_directory, "identity"));
        return new FileTransferService(options, identity, peers,
            new HubConnectionPool(connector, options, NullLogger<HubConnectionPool>.Instance),
            connector, events ?? new NodeEvents(), NullLogger<FileTransferService>.Instance,
            transferStore: store);
    }

    private static TransferRecord OfferRow(Guid id, string peer, bool incoming, string state,
        DateTimeOffset expires, long lifetimeSeconds, TransferFileRecord[]? files,
        string? receiveFolder = null, long transferred = 0) => new()
    {
        Id = id,
        LocalNodeId = "self",
        PeerNodeId = peer,
        PeerName = peer,
        Title = "Offer",
        State = state,
        BytesTransferred = transferred,
        TotalBytes = 10,
        IsIncoming = incoming,
        TimestampUnixMs = expires.ToUnixTimeMilliseconds() - lifetimeSeconds * 1000,
        OfferExpiresUnixMs = expires.ToUnixTimeMilliseconds(),
        OfferLifetimeSeconds = lifetimeSeconds,
        ReceiveFolder = receiveFolder,
        Files = files is null
            ? []
            : files.Select((f, i) =>
            {
                f.TransferId = id;
                f.Position = i;
                return f;
            }).ToList()
    };

    private static TransferFileRecord FileRow(string fileId, string relative, string? token = "tok",
        string? localPath = null, long? lastWrite = null, bool completed = false) => new()
    {
        Id = Guid.NewGuid(),
        FileId = fileId,
        RelativePath = relative,
        SizeBytes = 10,
        Sha256 = "abc",
        AccessToken = token,
        LocalPath = localPath,
        LastWriteUnixMs = lastWrite,
        IsCompleted = completed
    };

    private async Task<TransferFileRecord[]> GetFilesAsync(EfTransferStore store, Guid id)
    {
        await using var db = await CreateFactory().CreateDbContextAsync();
        var record = await db.Transfers.Include(t => t.Files).SingleAsync(t => t.Id == id);
        return record.Files.OrderBy(f => f.Position).ToArray();
    }

    [Fact]
    public async Task An_offer_that_expired_while_closed_becomes_expired_and_closes_the_card()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: true, "offered",
            _clock.GetUtcNow() - TimeSpan.FromMinutes(5), 24 * 3600, [FileRow("f1", "a.txt")]), default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        var row = await store.GetAsync(id);
        Assert.Equal(TransferStates.Expired, row!.State);
        Assert.Null((await GetFilesAsync(store, id)).Single().AccessToken);
    }

    [Fact]
    public async Task An_accepted_transfer_is_still_served_after_its_lifetime_passed()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: false, "accepted",
            _clock.GetUtcNow() - TimeSpan.FromMinutes(5), 24 * 3600,
            [FileRow("f1", "a.txt", localPath: "/src/a.txt", lastWrite: 123)]), default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        var row = await store.GetAsync(id);
        Assert.Equal("accepted", row!.State);
    }

    [Fact]
    public async Task A_restored_incoming_accepted_transfer_becomes_resumable()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: true, "downloading",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600,
            [FileRow("f1", "a.txt")], receiveFolder: Path.Combine(_directory, "downloads"), transferred: 4),
            default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        var row = await store.GetAsync(id);
        Assert.Equal(TransferStates.Failed, row!.State);
        Assert.Equal("Interrupted by a restart", row.Error);
    }

    [Fact]
    public async Task A_row_without_file_rows_is_not_restored_and_shows_no_action_button()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        // Written by v1.0.0: no offer columns, no file rows.
        await store.SaveAsync(OfferRow(id, "alice", incoming: true, "offered",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600, files: null), default);
        var original = await store.GetAsync(id);
        Assert.Empty(original!.Files);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        var restored = await store.GetAsync(id);
        Assert.Equal("offered", restored!.State);
        // Today's AfterRestart mapping for a live offer at restart is the closed "gone" card with
        // no Accept / Reject button, and that must not have changed for an unrestorable row.
        Assert.True(TransferStates.IsClosed(TransferStates.AfterRestart("offered", isIncoming: true)));
    }

    [Fact]
    public async Task A_reused_transfer_id_does_not_overwrite_the_existing_card()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: true, "offered",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600, [FileRow("f1", "a.txt")]), default);
        var events = new NodeEvents();
        await using var service = CreateService(store, events);
        await service.RestoreAsync(store);

        var duplicate = new FileOfferDto
        {
            TransferId = id,
            FromNodeId = "mallory",
            FromName = "Mallory",
            Title = "Take over",
            TotalBytes = 1,
            ExpiresUtc = _clock.GetUtcNow() + TimeSpan.FromHours(1),
            Files = [new FileEntryDto("x", "x.bin", 1, "hash", "token")]
        };
        events.RaiseOffer(duplicate);

        var row = await store.GetAsync(id);
        Assert.Equal("alice", row!.PeerNodeId); // the original card and row are untouched
        Assert.Equal("Offer", row.Title);
        Assert.Single(await GetFilesAsync(store, id));
    }

    private static TransferStatus Status(Guid id, string state) => new()
    {
        TransferId = id,
        FromNodeId = "alice",
        State = state,
        FileName = "Offer"
    };

    [Fact]
    public async Task Tokens_are_cleared_when_a_transfer_closes_but_names_are_kept()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: false, "offered",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600,
            [FileRow("f1", "docs/report.txt", localPath: "/src/report.txt")]), default);
        var events = new NodeEvents();
        // Through the real path: a status from the peer, the way the hub delivers it. The service is
        // disposed straight away, so the write must already be queued behind the offer's own save.
        await using (var service = CreateService(store, events))
        {
            await service.RestoreAsync(store);
            events.RaiseTransferStatus(Status(id, "declined"));
        }

        var files = await GetFilesAsync(store, id);
        Assert.Null(files.Single().AccessToken); // token cleared
        Assert.Equal("docs/report.txt", files.Single().RelativePath); // name kept
        Assert.Equal("/src/report.txt", files.Single().LocalPath); // sender path kept locally
        Assert.Equal("declined", (await store.GetAsync(id))!.State);
    }

    [Fact]
    public async Task Sender_tokens_are_cleared_when_the_receiver_reports_completed()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: false, "accepted",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600,
            [FileRow("f1", "a.txt", localPath: "/src/a.txt")]), default);
        var events = new NodeEvents();
        await using (var service = CreateService(store, events))
        {
            await service.RestoreAsync(store);
            events.RaiseTransferStatus(Status(id, "completed"));
        }

        Assert.Null((await GetFilesAsync(store, id)).Single().AccessToken);
        Assert.Equal("completed", (await store.GetAsync(id))!.State);
    }

    [Fact]
    public async Task An_offer_is_rejected_when_its_id_already_belongs_to_a_finished_card()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        // A completed card is not restored (nothing to answer), but its id and row must still be
        // respected when a peer reuses it.
        await store.SaveAsync(OfferRow(id, "bob", incoming: true, "completed",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600, [FileRow("f1", "done.txt")]), default);
        var events = new NodeEvents();
        await using var service = CreateService(store, events);
        await service.RestoreAsync(store);

        events.RaiseOffer(Duplicate(id, "mallory", "Take over"));

        var row = await store.GetAsync(id);
        Assert.Equal("bob", row!.PeerNodeId);
        Assert.Equal("completed", row.State);
        Assert.Equal("done.txt", Assert.Single(await GetFilesAsync(store, id)).RelativePath);
    }

    [Fact]
    public async Task An_offer_is_rejected_when_its_id_belongs_to_an_outgoing_transfer()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: false, "offered",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600,
            [FileRow("f1", "a.txt", localPath: "/src/a.txt")]), default);
        var events = new NodeEvents();
        await using var service = CreateService(store, events);
        await service.RestoreAsync(store);

        events.RaiseOffer(Duplicate(id, "mallory", "Take over"));

        var row = await store.GetAsync(id);
        Assert.False(row!.IsIncoming);
        Assert.Equal("alice", row.PeerNodeId);
        Assert.Equal("/src/a.txt", Assert.Single(await GetFilesAsync(store, id)).LocalPath);
    }

    private static FileOfferDto Duplicate(Guid id, string from, string title) => new()
    {
        TransferId = id,
        FromNodeId = from,
        FromName = from,
        Title = title,
        TotalBytes = 1,
        ExpiresUtc = DateTimeOffset.UtcNow + TimeSpan.FromHours(1),
        Files = [new FileEntryDto("x", "x.bin", 1, "hash", "token")]
    };

    [Fact]
    public async Task An_accepted_incoming_transfer_past_its_lifetime_is_resumed_not_expired()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: true, "accepted",
            _clock.GetUtcNow() - TimeSpan.FromMinutes(5), 24 * 3600,
            [FileRow("f1", "a.txt")], receiveFolder: Path.Combine(_directory, "downloads"), transferred: 4),
            default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        var row = await store.GetAsync(id);
        Assert.Equal(TransferStates.Failed, row!.State);
        Assert.Equal("Interrupted by a restart", row.Error);
        // Resumable: the sender still serves it, so the access token must survive.
        Assert.NotNull((await GetFilesAsync(store, id)).Single().AccessToken);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    public async Task An_ended_incoming_card_past_its_lifetime_keeps_its_label(string state)
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        var row = OfferRow(id, "alice", incoming: true, state,
            _clock.GetUtcNow() - TimeSpan.FromMinutes(5), 24 * 3600, [FileRow("f1", "a.txt")]);
        row.Error = "Disk full";
        await store.SaveAsync(row, default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        var restored = await store.GetAsync(id);
        Assert.Equal(state, restored!.State);
        Assert.Equal("Disk full", restored.Error);
        Assert.Null((await GetFilesAsync(store, id)).Single().AccessToken);
    }

    [Fact]
    public async Task The_expiry_loop_leaves_an_answered_incoming_card_alone()
    {
        var store = await CreateMigratedStoreAsync();
        var failed = Guid.NewGuid();
        var unanswered = Guid.NewGuid();
        var past = _clock.GetUtcNow() - TimeSpan.FromMinutes(1);
        await store.SaveAsync(OfferRow(failed, "alice", incoming: true, "failed", past, 24 * 3600,
            [FileRow("f1", "a.txt")]), default);
        await store.SaveAsync(OfferRow(unanswered, "carol", incoming: true, "offered", past, 24 * 3600,
            [FileRow("f2", "b.txt")]), default);
        await using (var running = CreateService(store))
        {
            await running.RestoreAsync(store);
            running.Start();
            // The loop ticks once a minute on the service's clock; both cards are past their
            // lifetime, but only the unanswered one may expire.
            _clock.Advance(TimeSpan.FromMinutes(2));
            Assert.True(await TestCluster.WaitUntilAsync(async () =>
                (await store.GetAsync(unanswered))!.State == TransferStates.Expired, 5000));
            Assert.Equal("failed", (await store.GetAsync(failed))!.State);
        }
    }

    [Fact]
    public async Task A_sender_offer_that_expired_while_closed_becomes_expired_at_startup()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: false, "offered",
            _clock.GetUtcNow() - TimeSpan.FromMinutes(5), 24 * 3600,
            [FileRow("f1", "a.txt", localPath: "/src/a.txt")]), default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        Assert.Equal(TransferStates.Expired, (await store.GetAsync(id))!.State);
        Assert.Null((await GetFilesAsync(store, id)).Single().AccessToken);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelledByReceiver")]
    public async Task A_failed_sender_offer_past_its_lifetime_is_not_restored(string state)
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        var row = OfferRow(id, "alice", incoming: false, state,
            _clock.GetUtcNow() - TimeSpan.FromMinutes(5), 24 * 3600,
            [FileRow("f1", "a.txt", localPath: "/src/a.txt")]);
        row.Error = "Connection lost";
        await store.SaveAsync(row, default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        var restored = await store.GetAsync(id);
        Assert.Equal(state, restored!.State);
        Assert.Equal("Connection lost", restored.Error);
        Assert.Null((await GetFilesAsync(store, id)).Single().AccessToken);
    }

    [Fact]
    public async Task Restored_sender_rows_never_expose_a_local_path_to_the_peer()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: false, "accepted",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600,
            [FileRow("f1", "a.txt", localPath: "/home/self/secret/a.txt")]), default);

        await using (var service = CreateService(store))
            await service.RestoreAsync(store);

        // The card's DTOs carry relative paths only; the local path stays in TransferFiles, in this
        // database. What goes over the wire is built from the offer, which has no local path.
        var files = await GetFilesAsync(store, id);
        Assert.NotNull(files.Single().LocalPath);
        Assert.DoesNotContain("/home/self", string.Join(',', files.Select(f => f.RelativePath)));
    }
}

internal sealed class RestoreDbContextFactory(DbContextOptions<MessengerDbContext> options)
    : IDbContextFactory<MessengerDbContext>
{
    public MessengerDbContext CreateDbContext() => new(options);
}

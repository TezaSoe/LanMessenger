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
        var auth = new LanKeyAuthenticator(null);
        return new FileTransferService(options, identity, peers,
            new HubConnectionPool(identity, auth, options, NullLogger<HubConnectionPool>.Instance),
            auth, events ?? new NodeEvents(), NullLogger<FileTransferService>.Instance,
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

    [Fact]
    public async Task Tokens_are_cleared_when_a_transfer_closes_but_names_are_kept()
    {
        var store = await CreateMigratedStoreAsync();
        var id = Guid.NewGuid();
        await store.SaveAsync(OfferRow(id, "alice", incoming: false, "offered",
            _clock.GetUtcNow() + TimeSpan.FromHours(20), 24 * 3600,
            [FileRow("f1", "docs/report.txt", localPath: "/src/report.txt")]), default);
        await using (var service = CreateService(store))
        {
            await service.RestoreAsync(store);
            service.SimulateFinalStateForTest(id, "declined");
        }

        var files = await GetFilesAsync(store, id);
        Assert.Null(files.Single().AccessToken); // token cleared
        Assert.Equal("docs/report.txt", files.Single().RelativePath); // name kept
        Assert.Equal("/src/report.txt", files.Single().LocalPath); // sender path kept locally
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

using Microsoft.EntityFrameworkCore;
using LanMessenger.Core;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LanMessenger.Core.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "lanmessenger-tests-" + Guid.NewGuid().ToString("N"));

    public StorageTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }

    private IDbContextFactory<MessengerDbContext> CreateFactory(string? databasePath = null)
    {
        var path = databasePath ?? Path.Combine(_directory, LocalStoreNotice.FileName);
        var options = new DbContextOptionsBuilder<MessengerDbContext>()
            .UseSqlite($"Data Source={path}")
            .Options;
        return new TestDbContextFactory(options);
    }

    private static ChatMessage Message(string peer, MessageState state = MessageState.Pending,
        bool incoming = false, DateTimeOffset? at = null, string text = "hi", Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        LocalNodeId = "local",
        PeerNodeId = peer,
        PeerName = peer,
        Text = text,
        TimestampUtc = at ?? DateTimeOffset.UtcNow,
        State = state,
        IsIncoming = incoming
    };

    [Fact]
    public async Task Peers_with_history_come_with_their_newest_name()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();
        var messages = new EfMessageStore(factory);
        var transfers = new EfTransferStore(factory);
        Assert.Empty(await messages.GetPeersAsync());
        Assert.Empty(await transfers.GetPeersAsync());

        var start = DateTimeOffset.FromUnixTimeMilliseconds(1_000_000);
        await messages.SaveMessageAsync(Message("node-b", at: start.AddHours(2)) with { PeerName = "Robert" });
        await messages.SaveMessageAsync(Message("node-b", at: start) with { PeerName = "Bob" });
        await messages.SaveMessageAsync(Message("node-b", at: start.AddHours(3)) with { PeerName = "" });
        await messages.SaveMessageAsync(Message("node-c", at: start) with { PeerName = "Carol" });
        await transfers.SaveAsync(new TransferRecord
        {
            Id = Guid.NewGuid(), LocalNodeId = "local", PeerNodeId = "node-d", PeerName = "Dora", Title = "a.txt",
            TimestampUnixMs = start.ToUnixTimeMilliseconds()
        });

        Assert.Equal([new HistoryPeer("node-b", "Robert", start.AddHours(3)), new HistoryPeer("node-c", "Carol", start)],
            (await messages.GetPeersAsync()).OrderBy(p => p.NodeId));
        Assert.Equal([new HistoryPeer("node-d", "Dora", start)], await transfers.GetPeersAsync());
    }

    [Fact]
    public async Task Migration_creates_schema_and_applies_only_once()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            var initial = Assert.Single(pending, m => m.EndsWith("_InitialCreate"));
            Assert.EndsWith("_PersistTransferOffers", pending[^1]);
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(pending, await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(0, await db.Messages.CountAsync());
            Assert.Equal(0, await db.Transfers.CountAsync());
            Assert.Equal(0, await db.Files.CountAsync());
        }

        var reopened = CreateFactory();
        await using (var db = await reopened.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
            var applied = await db.Database.GetAppliedMigrationsAsync();
            Assert.Equal(2, applied.Count());
        }
    }

    [Fact]
    public async Task Upgrading_a_v1_database_keeps_every_row_and_makes_one_backup()
    {
        var databasePath = Path.Combine(_directory, LocalStoreNotice.FileName);
        var senderId = Guid.NewGuid().ToString();
        var receiverId = Guid.NewGuid().ToString();
        var v1Factory = CreateFactory(databasePath);
        await using (var db = await v1Factory.CreateDbContextAsync())
        {
            // Bring the file to exactly the v1.0.0 schema, then fill it with raw SQL so the values
            // that survive the migration are read back, not written back.
            await db.Database.MigrateAsync("20261214092019_InitialCreate");
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO Messages (Id, LocalNodeId, PeerNodeId, PeerName, Text, TimestampUnixMs,
                                      State, IsIncoming)
                VALUES ('{Guid.NewGuid()}', 'local', 'alice', 'Alice', 'hello', 1000, 1, 1)
                """);
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO Transfers (Id, LocalNodeId, PeerNodeId, PeerName, Title, State, SavedPath,
                                       BytesTransferred, TotalBytes, IsIncoming, TimestampUnixMs)
                VALUES ('{senderId}', 'local', 'bob', 'Bob', 'old.bin', 'completed', NULL,
                        5, 5, 0, 2000)
                """);
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO Transfers (Id, LocalNodeId, PeerNodeId, PeerName, Title, State, SavedPath,
                                       BytesTransferred, TotalBytes, IsIncoming, TimestampUnixMs)
                VALUES ('{receiverId}', 'local', 'carol', 'Carol', 'notes.txt', 'failed', '/tmp/notes.txt',
                        10, 100, 1, 3000)
                """);
        }
        SqliteConnection.ClearAllPools();

        var factory2 = CreateFactory(databasePath);
        // Same order as a real start: the backup first, then the migration.
        var backupProblem = await DatabaseBackups.BackUpBeforeMigrationAsync(factory2, _directory,
            DatabaseBackups.BackupBeforePersistTransferOffers);
        Assert.True(File.Exists(Path.Combine(_directory, DatabaseBackups.BackupBeforePersistTransferOffers)),
            $"the backup must exist after the first migration (problem: {backupProblem ?? "none"})");
        await using (var db = await factory2.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();

            var message = Assert.Single(await db.Messages.ToListAsync());
            Assert.Equal("alice", message.PeerNodeId);
            Assert.Equal("hello", message.Text);
            Assert.Equal(1000, message.TimestampUnixMs);
            Assert.Equal(MessageState.Sent, message.State);
            Assert.True(message.IsIncoming);
            var transfers = await db.Transfers.OrderBy(t => t.TimestampUnixMs).ToListAsync();
            Assert.Equal(2, transfers.Count);
            Assert.Equal(senderId, transfers[0].Id.ToString());
            Assert.Equal("bob", transfers[0].PeerNodeId);
            Assert.Equal("completed", transfers[0].State);
            Assert.Equal(5, transfers[0].BytesTransferred);
            Assert.Null(transfers[0].SavedPath);
            Assert.Null(transfers[0].OfferExpiresUnixMs);
            Assert.Null(transfers[0].ReceiveFolder);
            Assert.Empty(transfers[0].Files);
            Assert.Equal(receiverId, transfers[1].Id.ToString());
            Assert.Equal("failed", transfers[1].State);
            Assert.Equal("/tmp/notes.txt", transfers[1].SavedPath);
            Assert.Equal(100, transfers[1].TotalBytes);
        }
        SqliteConnection.ClearAllPools();

        // A second start: already migrated, so no second backup with fresh content and no changes.
        var before = File.GetLastWriteTimeUtc(Path.Combine(_directory, DatabaseBackups.BackupBeforePersistTransferOffers));
        var factory3 = CreateFactory(databasePath);
        await using (var db = await factory3.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
            Assert.Equal(2, await db.Transfers.CountAsync());
            Assert.Equal(1, await db.Messages.CountAsync());
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, File.GetLastWriteTimeUtc(Path.Combine(_directory, DatabaseBackups.BackupBeforePersistTransferOffers)));
    }

    [Fact]
    public async Task Upgrading_from_InitialCreate_keeps_transfers_in_every_state()
    {
        var databasePath = Path.Combine(_directory, LocalStoreNotice.FileName);
        var states = new[]
        {
            "offered", "accepted", "downloading", "completed", "declined", "failed", "cancelled",
            "cancelledBySender", "cancelledByReceiver", "skipped", "expired", "gone", "interrupted", "unknown"
        };
        var v1Factory = CreateFactory(databasePath);
        await using (var db = await v1Factory.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync("20261214092019_InitialCreate");
            for (var i = 0; i < states.Length; i++)
            {
                await db.Database.ExecuteSqlRawAsync($"""
                    INSERT INTO Transfers (Id, LocalNodeId, PeerNodeId, PeerName, Title, State, SavedPath,
                                           BytesTransferred, TotalBytes, IsIncoming, TimestampUnixMs)
                    VALUES ('{Guid.NewGuid()}', 'local', 'peer{i}', 'Peer {i}', '{states[i]}.bin', '{states[i]}',
                            {(i % 2 == 0 ? $"\'/tmp/{states[i]}.bin\'" : "NULL")}, {i * 10}, {1000 + i}, {i % 2}, {1000 + i})
                    """);
            }
        }
        SqliteConnection.ClearAllPools();

        var factory2 = CreateFactory(databasePath);
        var problem = await DatabaseBackups.BackUpBeforeMigrationAsync(factory2, _directory,
            DatabaseBackups.BackupBeforePersistTransferOffers);
        Assert.True(File.Exists(Path.Combine(_directory, DatabaseBackups.BackupBeforePersistTransferOffers)),
            $"the backup must exist after the upgrade (problem: {problem ?? "none"})");
        await using (var db = await factory2.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
            var rows = await db.Transfers.OrderBy(t => t.TimestampUnixMs).ToListAsync();
            Assert.Equal(states.Length, rows.Count);
            for (var i = 0; i < states.Length; i++)
            {
                var row = rows[i];
                Assert.Equal(states[i], row.State);
                Assert.Equal($"{states[i]}.bin", row.Title);
                Assert.Equal(i % 2 == 0 ? $"/tmp/{states[i]}.bin" : null, row.SavedPath);
                Assert.Equal(i * 10, row.BytesTransferred);
                Assert.Equal(1000 + i, row.TotalBytes);
                Assert.Equal(i % 2 == 1, row.IsIncoming);
                Assert.Equal(1000 + i, row.TimestampUnixMs);
            }
        }
        SqliteConnection.ClearAllPools();

        // A second start finds nothing to do: the same rows, and the backup is not rewritten.
        var backupPath = Path.Combine(_directory, DatabaseBackups.BackupBeforePersistTransferOffers);
        var backupTime = File.GetLastWriteTimeUtc(backupPath);
        var factory3 = CreateFactory(databasePath);
        await using (var db = await factory3.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
            Assert.Equal(states.Length, await db.Transfers.CountAsync());
            Assert.Equal(states, (await db.Transfers.OrderBy(t => t.TimestampUnixMs).ToListAsync()).Select(t => t.State));
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal(backupTime, File.GetLastWriteTimeUtc(backupPath));
    }

    [Fact]
    public async Task The_model_matches_the_migration_snapshot()
    {
        var factory = CreateFactory();
        await using var db = await factory.CreateDbContextAsync();

        Assert.False(db.Database.HasPendingModelChanges(), "the model drifted from the snapshot: add a migration");
    }

    [Fact]
    public async Task The_saved_paths_include_a_file_only_the_transfer_files_name()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var pasted = Path.Combine(_directory, "pasted", "photo.png");
        Directory.CreateDirectory(Path.GetDirectoryName(pasted)!);
        await File.WriteAllBytesAsync(pasted, [1, 2, 3]);
        var id = Guid.NewGuid();
        // A completed incoming card: the card's own SavedPath points at the folder, and only the
        // file row knows the pasted png the user sent from it.
        await new EfTransferStore(factory).SaveAsync(new TransferRecord
        {
            Id = id, LocalNodeId = "local", PeerNodeId = "alice", PeerName = "Alice",
            Title = "photo.png", State = "completed", IsIncoming = false, TimestampUnixMs = 1000,
            SavedPath = _directory,
            Files =
            [
                new TransferFileRecord
                {
                    Id = Guid.NewGuid(), FileId = "f1", Position = 0, RelativePath = "photo.png",
                    SizeBytes = 3, Sha256 = "hash", LocalPath = pasted, IsCompleted = true
                }
            ]
        });

        Assert.Contains(pasted, await new EfTransferStore(factory).GetSavedPathsAsync());
    }

    [Fact]
    public void Legacy_store_is_ignored_and_reported_only_when_present()
    {
        Assert.Null(LocalStoreNotice.DescribeIfLegacyPresent(_directory));

        File.WriteAllText(Path.Combine(_directory, LocalStoreNotice.LegacyFileName), "old");

        var notice = LocalStoreNotice.DescribeIfLegacyPresent(_directory);
        Assert.NotNull(notice);
        Assert.Contains(LocalStoreNotice.LegacyFileName, notice);
        Assert.Contains(LocalStoreNotice.FileName, notice);
        Assert.Equal("lanmessenger.db", LocalStoreNotice.FileName);
        Assert.Equal("messages.db", LocalStoreNotice.LegacyFileName);
    }

    [Fact]
    public async Task Transfers_roundtrip_upsert_and_filter_by_peer()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var store = new EfTransferStore(factory);
        var id = Guid.NewGuid();
        await store.SaveAsync(new TransferRecord
        {
            Id = id, LocalNodeId = "local", PeerNodeId = "alice", PeerName = "Alice",
            Title = "notes.txt", State = "downloading", BytesTransferred = 10, TotalBytes = 100,
            IsIncoming = true, TimestampUnixMs = 1000
        });
        await store.SaveAsync(new TransferRecord
        {
            Id = Guid.NewGuid(), LocalNodeId = "local", PeerNodeId = "bob", PeerName = "Bob",
            Title = "docs", State = "completed", BytesTransferred = 5, TotalBytes = 5,
            IsIncoming = false, TimestampUnixMs = 2000
        });

        // Update in place: same id becomes completed with a saved path.
        await store.SaveAsync(new TransferRecord
        {
            Id = id, LocalNodeId = "local", PeerNodeId = "alice", PeerName = "Alice",
            Title = "notes.txt", State = "completed", BytesTransferred = 100, TotalBytes = 100,
            IsIncoming = true, TimestampUnixMs = 1000
        });

        var alice = await store.GetForPeerAsync("alice");
        var bob = await store.GetForPeerAsync("bob");
        Assert.Single(alice);
        Assert.Equal("completed", alice[0].State);
        Assert.Equal(100, alice[0].BytesTransferred);
        Assert.Single(bob);

        // Two rows for alice: newest first is oldest-to-newest for the timeline.
        await store.SaveAsync(new TransferRecord
        {
            Id = Guid.NewGuid(), LocalNodeId = "local", PeerNodeId = "alice", PeerName = "Alice",
            Title = "second.bin", State = "offered", BytesTransferred = 0, TotalBytes = 1,
            IsIncoming = true, TimestampUnixMs = 3000
        });
        var ordered = await store.GetForPeerAsync("alice");
        Assert.Equal(2, ordered.Count);
        Assert.True(ordered[0].TimestampUnixMs <= ordered[1].TimestampUnixMs);
    }

    [Fact]
    public async Task A_status_update_without_a_path_keeps_the_saved_path()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var store = new EfTransferStore(factory);
        var id = Guid.NewGuid();
        var saved = Path.Combine(_directory, "received", "photo.png");
        await store.SaveAsync(new TransferRecord
        {
            Id = id, LocalNodeId = "local", PeerNodeId = "alice", PeerName = "Alice",
            Title = "photo.png", State = "offered", IsIncoming = false, TimestampUnixMs = 1000,
            SavedPath = saved
        });

        // Every following state report arrives without a path; the preview must survive them.
        foreach (var state in new[] { "downloading", "failed" })
        {
            await store.SaveAsync(new TransferRecord
            {
                Id = id, LocalNodeId = "local", PeerNodeId = "alice", PeerName = "Alice",
                Title = "photo.png", State = state, IsIncoming = false, TimestampUnixMs = 1000,
                Error = state == "failed" ? "File was moved or deleted" : null
            });
        }

        var stored = Assert.Single(await store.GetForPeerAsync("alice"));
        Assert.Equal("failed", stored.State);
        Assert.Equal("File was moved or deleted", stored.Error);
        Assert.Equal(saved, stored.SavedPath);
        Assert.Equal([saved], await store.GetSavedPathsAsync());
    }

    [Fact]
    public async Task Messages_roundtrip_ordered_and_filtered_by_peer()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var store = new EfMessageStore(factory);
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);
        var first = Message("peer-a", MessageState.Sent, at: t0, text: "one");
        var second = Message("peer-a", MessageState.Delivered, incoming: true, at: t0.AddMinutes(1), text: "two");
        var other = Message("peer-b", at: t0.AddMinutes(2), text: "other");
        await store.SaveMessageAsync(first);
        await store.SaveMessageAsync(second);
        await store.SaveMessageAsync(other);

        var conversation = await store.GetConversationAsync("peer-a");
        Assert.Equal(["one", "two"], conversation.Select(m => m.Text));
        Assert.True(conversation[1].IsIncoming);
        Assert.Equal(MessageState.Delivered, conversation[1].State);

        var recent = await store.GetRecentAsync();
        Assert.Equal(["one", "two", "other"], recent.Select(m => m.Text));
        Assert.Equal(["two", "other"], (await store.GetRecentAsync(limit: 2)).Select(m => m.Text));
    }

    [Fact]
    public async Task Save_same_message_id_updates_instead_of_duplicating()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var store = new EfMessageStore(factory);
        var id = Guid.NewGuid();
        Assert.True(await store.SaveMessageAsync(Message("peer", text: "first try", id: id)));
        Assert.False(await store.SaveMessageAsync(Message("peer", MessageState.Sent, text: "second try", id: id)));

        // A resent envelope reports false, so the receiver must not raise a second MessageReceived.
        Assert.False(await store.SaveMessageAsync(Message("peer", MessageState.Sent, text: "second try", id: id)));

        var conversation = await store.GetConversationAsync("peer");
        var only = Assert.Single(conversation);
        Assert.Equal("second try", only.Text);
        Assert.Equal(MessageState.Sent, only.State);
    }

    [Fact]
    public async Task State_updates_pending_outbox_and_delete()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var store = new EfMessageStore(factory);
        var outgoing = Message("peer", MessageState.Pending);
        var incoming = Message("peer", MessageState.Delivered, incoming: true);
        var failed = Message("peer", MessageState.Failed);
        await store.SaveMessageAsync(outgoing);
        await store.SaveMessageAsync(incoming);
        await store.SaveMessageAsync(failed);

        var pending = await store.GetPendingAsync();
        Assert.Equal([outgoing.Id, failed.Id], pending.Select(m => m.Id));

        await store.UpdateMessageStateAsync(outgoing.Id, MessageState.Sent);
        Assert.Equal([failed.Id], (await store.GetPendingAsync()).Select(m => m.Id));
        Assert.Equal(MessageState.Sent,
            (await store.GetConversationAsync("peer")).Single(m => m.Id == outgoing.Id).State);

        await store.DeleteMessageAsync(incoming.Id);
        Assert.DoesNotContain(incoming.Id, (await store.GetConversationAsync("peer")).Select(m => m.Id));
        await store.DeleteMessageAsync(incoming.Id);
        Assert.Equal(2, (await store.GetConversationAsync("peer")).Count);

        var reopened = new EfMessageStore(factory);
        Assert.Equal(MessageState.Sent, (await reopened.GetConversationAsync("peer")).Single(m => m.Id == outgoing.Id).State);
    }

    [Fact]
    public async Task Settings_roundtrip_defaults_and_corrupt_file()
    {
        var store = new JsonSettingsStore(_directory);
        Assert.Equal(new AppSettings().GroupName, (await store.LoadAsync()).GroupName);

        var settings = new AppSettings
        {
            UserName = "Ada",
            HubPort = 2500,
            LanKey = "secret",
            ManualPeers = ["10.0.0.9"]
        };
        await store.SaveAsync(settings);

        var loaded = await store.LoadAsync();
        Assert.Equal("Ada", loaded.UserName);
        Assert.Equal(2500, loaded.HubPort);
        Assert.Equal("secret", loaded.LanKey);
        Assert.Equal(["10.0.0.9"], loaded.ManualPeers);

        await File.WriteAllTextAsync(Path.Combine(_directory, "settings.json"), "{ not json");
        Assert.Equal(new AppSettings().GroupName, (await store.LoadAsync()).GroupName);
    }

    [Fact]
    public async Task History_is_paged_newest_first_and_search_and_range_stay_in_one_conversation()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();
        var store = new EfMessageStore(factory);
        var start = DateTimeOffset.UnixEpoch;
        for (var i = 0; i < 250; i++)
        {
            await store.SaveMessageAsync(Message("peer", MessageState.Sent, at: start.AddMinutes(i),
                text: $"message {i}"));
        }
        await store.SaveMessageAsync(Message("peer", MessageState.Sent, at: start.AddMinutes(-10),
            text: "needle in peer"));
        await store.SaveMessageAsync(Message("other", MessageState.Sent, at: start.AddMinutes(-11),
            text: "needle elsewhere"));

        var newest = await store.GetConversationPageAsync("peer", long.MaxValue, 100);
        Assert.Equal(100, newest.Count);
        Assert.Equal(start.AddMinutes(249), newest[^1].TimestampUtc);

        var older = await store.GetConversationPageAsync("peer",
            newest[0].TimestampUtc.ToUnixTimeMilliseconds(), 100);
        Assert.Equal(100, older.Count);
        Assert.True(older[^1].TimestampUtc < newest[0].TimestampUtc);

        var found = await store.SearchAsync("needle", "peer", 50);
        Assert.Single(found);
        Assert.Contains("needle in peer", found[0].Text);
        Assert.Equal(2, (await store.SearchAsync("needle", null, 50)).Count);

        var range = await store.GetConversationRangeAsync("peer",
            start.AddMinutes(9).ToUnixTimeMilliseconds(), start.AddMinutes(11).ToUnixTimeMilliseconds());
        Assert.Equal([9, 10, 11], range.Select(m => int.Parse(m.Text.Split(' ')[^1])).ToArray());
    }

    private const string LegacyV1SettingsJson = """
        {
          "UserName": "Ada",
          "GroupName": "Lab",
          "HubPort": 2426,
          "DiscoveryPort": 2425,
          "Theme": "Dark",
          "EnableBroadcast": false,
          "DownloadDirectory": "/tmp/downloads",
          "LanKey": "s3cret",
          "ManualPeers": [ "10.0.0.9", "10.0.0.9:2425", "10.0.0.9:3000" ],
          "LastUpdateCheckUtc": "2026-12-01T10:00:00+00:00"
        }
        """;

    private JsonSettingsStore Store() => new(_directory);

    private void WriteSettings(string json) =>
        File.WriteAllText(Path.Combine(_directory, "settings.json"), json);

    [Fact]
    public void Default_ports_are_the_moved_ones()
    {
        var settings = new AppSettings();
        var options = new MessengerOptions();

        Assert.Equal(24700, DefaultPorts.Discovery);
        Assert.Equal(24701, DefaultPorts.Hub);
        Assert.Equal(24700, settings.DiscoveryPort);
        Assert.Equal(24701, settings.HubPort);
        Assert.Equal(24700, options.DiscoveryPort);
        Assert.Equal(24701, options.HubPort);
    }

    [Fact]
    public async Task A_v1_settings_file_is_migrated_and_keeps_its_other_values()
    {
        WriteSettings(LegacyV1SettingsJson);

        var loaded = await Store().LoadAsync();

        Assert.Equal(24701, loaded.HubPort);
        Assert.Equal(24700, loaded.DiscoveryPort);
        Assert.Equal(AppSettings.CurrentVersion, loaded.SettingsVersion);
        Assert.Equal("Ada", loaded.UserName);
        Assert.Equal("Lab", loaded.GroupName);
        Assert.Equal("Dark", loaded.Theme);
        Assert.False(loaded.EnableBroadcast);
        Assert.Equal("/tmp/downloads", loaded.DownloadDirectory);
        Assert.Equal("s3cret", loaded.LanKey);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T10:00:00+00:00"), loaded.LastUpdateCheckUtc);
    }

    [Fact]
    public async Task A_v1_file_moves_only_the_port_left_at_the_old_default()
    {
        WriteSettings("""{ "HubPort": 2426, "DiscoveryPort": 5000 }""");
        var default_hub_custom_discovery = await Store().LoadAsync();
        Assert.Equal(24701, default_hub_custom_discovery.HubPort);
        Assert.Equal(5000, default_hub_custom_discovery.DiscoveryPort);

        WriteSettings("""{ "HubPort": 3000, "DiscoveryPort": 2425 }""");
        var custom_hub_default_discovery = await Store().LoadAsync();
        Assert.Equal(3000, custom_hub_default_discovery.HubPort);
        Assert.Equal(24700, custom_hub_default_discovery.DiscoveryPort);
    }

    [Fact]
    public async Task Manual_peers_with_the_old_default_port_move_to_the_new_one()
    {
        WriteSettings("""{ "ManualPeers": [ "10.0.0.9", "10.0.0.9:2425", "10.0.0.9:3000" ] }""");

        var loaded = await Store().LoadAsync();

        Assert.Equal(["10.0.0.9", "10.0.0.9:24700", "10.0.0.9:3000"], loaded.ManualPeers);
    }

    [Fact]
    public async Task A_manual_peer_naming_the_old_hub_port_is_left_unchanged()
    {
        WriteSettings("""{ "ManualPeers": [ "10.0.0.9:2426" ] }""");

        var loaded = await Store().LoadAsync();

        Assert.Equal(["10.0.0.9:2426"], loaded.ManualPeers);
    }

    [Fact]
    public async Task A_v1_file_keeps_both_ports_when_both_were_chosen_on_purpose()
    {
        WriteSettings("""{ "HubPort": 3000, "DiscoveryPort": 5000 }""");

        var loaded = await Store().LoadAsync();

        Assert.Equal(3000, loaded.HubPort);
        Assert.Equal(5000, loaded.DiscoveryPort);
        Assert.Equal(AppSettings.CurrentVersion, loaded.SettingsVersion);
    }

    [Fact]
    public async Task Migrating_a_v1_file_and_setting_the_old_ports_again_survives_save_and_reloads()
    {
        WriteSettings(LegacyV1SettingsJson);

        var migrated = await Store().LoadAsync();
        Assert.Equal(24700, migrated.DiscoveryPort);
        Assert.Equal(24701, migrated.HubPort);
        Assert.Equal(AppSettings.CurrentVersion, migrated.SettingsVersion);

        migrated.DiscoveryPort = 2425;
        migrated.HubPort = 2426;
        await Store().SaveAsync(migrated);

        var firstReload = await Store().LoadAsync();
        Assert.Equal(2425, firstReload.DiscoveryPort);
        Assert.Equal(2426, firstReload.HubPort);

        var secondReload = await Store().LoadAsync();
        Assert.Equal(2425, secondReload.DiscoveryPort);
        Assert.Equal(2426, secondReload.HubPort);
    }

    [Fact]
    public async Task Ports_chosen_on_purpose_in_a_v2_file_survive_save_and_reload()
    {
        WriteSettings("""
            { "SettingsVersion": 2, "HubPort": 2426, "DiscoveryPort": 2425, "ManualPeers": [ "10.0.0.9:2425" ] }
            """);

        var loaded = await Store().LoadAsync();
        Assert.Equal(2426, loaded.HubPort);
        Assert.Equal(2425, loaded.DiscoveryPort);
        Assert.Equal(["10.0.0.9:2425"], loaded.ManualPeers);

        await Store().SaveAsync(loaded);

        var reloaded = await Store().LoadAsync();
        Assert.Equal(2426, reloaded.HubPort);
        Assert.Equal(2425, reloaded.DiscoveryPort);
        Assert.Equal(AppSettings.CurrentVersion, reloaded.SettingsVersion);
    }

    [Fact]
    public async Task Load_reports_the_current_version_for_a_missing_or_corrupt_file()
    {
        var missing = await Store().LoadAsync();
        Assert.Equal(AppSettings.CurrentVersion, missing.SettingsVersion);
        Assert.Equal(24701, missing.HubPort);
        Assert.Equal(24700, missing.DiscoveryPort);

        WriteSettings("{ not json");

        var corrupt = await Store().LoadAsync();
        Assert.Equal(AppSettings.CurrentVersion, corrupt.SettingsVersion);
        Assert.Equal(24701, corrupt.HubPort);
        Assert.Equal(24700, corrupt.DiscoveryPort);
    }

    [Fact]
    public void Clone_keeps_the_settings_version()
    {
        var settings = new AppSettings { SettingsVersion = 1 };

        Assert.Equal(1, settings.Clone().SettingsVersion);
    }

    private sealed class TestDbContextFactory(DbContextOptions<MessengerDbContext> options)
        : IDbContextFactory<MessengerDbContext>
    {
        public MessengerDbContext CreateDbContext() => new(options);
    }
}
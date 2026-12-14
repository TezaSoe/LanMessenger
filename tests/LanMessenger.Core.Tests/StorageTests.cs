using Microsoft.EntityFrameworkCore;
using LanMessenger.Core;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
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
    public async Task Migration_creates_schema_and_applies_only_once()
    {
        var factory = CreateFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            var initial = Assert.Single(pending);
            Assert.EndsWith("_InitialCreate", initial);
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(initial, Assert.Single(await db.Database.GetAppliedMigrationsAsync()));
            Assert.Equal(0, await db.Messages.CountAsync());
            Assert.Equal(0, await db.Transfers.CountAsync());
        }

        var reopened = CreateFactory();
        await using (var db = await reopened.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
            var applied = await db.Database.GetAppliedMigrationsAsync();
            Assert.Single(applied);
        }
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

    private sealed class TestDbContextFactory(DbContextOptions<MessengerDbContext> options)
        : IDbContextFactory<MessengerDbContext>
    {
        public MessengerDbContext CreateDbContext() => new(options);
    }
}

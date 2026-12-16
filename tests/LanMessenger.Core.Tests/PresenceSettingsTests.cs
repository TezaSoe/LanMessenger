using Microsoft.EntityFrameworkCore;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using Presence = LanMessenger.Core.Presence;
using Xunit;

namespace LanMessenger.Core.Tests;

public class PresenceSettingsTests
{
    [Fact]
    public async Task Presence_mode_survives_a_restart_of_the_settings_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lanmessenger-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(folder);
            var settings = new AppSettings { UserName = "Dana", PresenceMode = Presence.PresenceMode.Busy };
            await store.SaveAsync(settings);

            // A fresh store, as after a restart: the saved mode comes back.
            var reloaded = await new JsonSettingsStore(folder).LoadAsync();
            Assert.Equal(Presence.PresenceMode.Busy, reloaded.PresenceMode);
            Assert.Contains("\"Busy\"", await File.ReadAllTextAsync(Path.Combine(folder, "settings.json")));

            // A file without the field (an older settings.json) defaults to Automatic.
            var oldFolder = Path.Combine(folder, "old");
            Directory.CreateDirectory(oldFolder);
            await File.WriteAllTextAsync(Path.Combine(oldFolder, "settings.json"),
                """{"UserName":"Dana"}""");
            var old = await new JsonSettingsStore(oldFolder).LoadAsync();
            Assert.Equal(Presence.PresenceMode.Automatic, old.PresenceMode);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Presence_mode_survives_a_full_node_restart()
    {
        await using var cluster = new TestCluster();
        var dataDir = Path.Combine(cluster.Root, "restart");
        var first = await cluster.AddNodeAsync("Dana", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            dataDir: dataDir);
        await first.SetPresenceModeAsync(Presence.PresenceMode.Busy);
        Assert.Equal(Presence.PresenceStatus.Busy, first.Discovery.SelfStatus);
        await first.DisposeAsync();

        var second = await cluster.AddNodeAsync("Dana", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            dataDir: dataDir);
        Assert.Equal(Presence.PresenceMode.Busy, second.PresenceMode);
        Assert.Equal(Presence.PresenceStatus.Busy, second.Discovery.SelfStatus);
        Assert.Equal(Presence.PresenceStatus.Busy, second.Self.Status);
    }

    [Fact]
    public async Task Emoji_survive_save_and_search_unchanged()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lanmessenger-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            const string text = "Hello 👨‍👩‍👧‍👦 and 🇩🇪 and 👍🏽!";
            var options = new DbContextOptionsBuilder<MessengerDbContext>()
                .UseSqlite($"Data Source={Path.Combine(directory, LocalStoreNotice.FileName)}")
                .Options;
            var factory = new TestDbContextFactory(options);
            await using (var db = factory.CreateDbContext())
                await db.Database.MigrateAsync();
            var store = new EfMessageStore(factory);
            var id = Guid.NewGuid();
            await store.SaveMessageAsync(new ChatMessage
            {
                Id = id,
                LocalNodeId = "me",
                PeerNodeId = "peer-a",
                PeerName = "Alice",
                Text = text,
                TimestampUtc = DateTimeOffset.UtcNow,
                State = MessageState.Delivered,
                IsIncoming = false
            });

            var conversation = await store.GetConversationAsync("peer-a");
            Assert.Equal(text, Assert.Single(conversation).Text);

            var found = await store.SearchAsync("👨‍👩‍👧‍👦", "peer-a", 20);
            Assert.Equal(id, Assert.Single(found).Id);
            Assert.Equal(text, found[0].Text);

            var range = await store.GetConversationRangeAsync("peer-a",
                DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeMilliseconds(),
                DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds());
            Assert.Equal(text, Assert.Single(range).Text);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<MessengerDbContext> options)
        : IDbContextFactory<MessengerDbContext>
    {
        public MessengerDbContext CreateDbContext() => new(options);
    }
}

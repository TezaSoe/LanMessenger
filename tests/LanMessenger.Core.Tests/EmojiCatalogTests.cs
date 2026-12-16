using LanMessenger.Core.Emoji;
using LanMessenger.Core.Models;
using Xunit;

namespace LanMessenger.Core.Tests;

public class EmojiCatalogTests
{
    [Fact]
    public void Truncate_keeps_a_joined_emoji_whole()
    {
        // Family: man + ZWJ + woman + ZWJ + girl + ZWJ + boy — 7 code points, one grapheme.
        var family = "👨‍👩‍👧‍👦";
        Assert.Equal(1, EmojiCatalog.GraphemeCount(family));

        // A limit that would cut it in half must keep it whole and add the suffix instead.
        Assert.Equal("…" , EmojiCatalog.Truncate(family, 0));
        Assert.Equal(family, EmojiCatalog.Truncate(family, 1));
        Assert.Equal(family, EmojiCatalog.Truncate(family, 5));
    }

    [Fact]
    public void Truncate_keeps_a_skin_tone_and_a_flag_whole()
    {
        var thumbsUpMedium = "👍🏽";
        Assert.Equal(1, EmojiCatalog.GraphemeCount(thumbsUpMedium));
        Assert.Equal("…", EmojiCatalog.Truncate(thumbsUpMedium, 0));

        // Flag of Germany: two regional indicators, one grapheme.
        var flag = "🇩🇪";
        Assert.Equal(1, EmojiCatalog.GraphemeCount(flag));
        Assert.Equal("🇩🇪…", EmojiCatalog.Truncate(flag + "!", 1)); // flag kept whole
        Assert.Equal("🇩🇪!", EmojiCatalog.Truncate(flag + "!", 2));
    }

    [Fact]
    public void Truncate_shortens_plain_text_and_counts_emoji_as_one()
    {
        Assert.Equal("abc…", EmojiCatalog.Truncate("abcdef", 3));
        Assert.Equal("a👍b", EmojiCatalog.Truncate("a👍b", 3));
        Assert.Equal("a👍…", EmojiCatalog.Truncate("a👍bcd", 2));
    }

    [Fact]
    public void Catalog_has_the_requested_categories_and_about_150_emoji()
    {
        var expected = new[] { "Smileys", "Gestures", "Hearts", "Animals", "Food", "Activities", "Objects", "Symbols" };
        Assert.True(expected.All(EmojiCatalog.Categories.ContainsKey), "a category is missing");
        var total = EmojiCatalog.Categories.Values.Sum(c => c.Distinct().Count());
        Assert.InRange(total, 140, 700);
    }

    [Fact]
    public async Task Emoji_survive_a_send_between_two_real_nodes_unchanged()
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort());
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), [a]);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null));

        const string text = "Hi 👨‍👩‍👧‍👦 and 🇩🇪 and 👍🏽!";
        var received = TestCluster.WaitForAsync<ChatMessage>(handler =>
            b.Messaging.MessageReceived += (_, message) => handler(message));
        var sent = await a.Messaging.SendTextAsync([b.Self.NodeId], text);
        Assert.Equal(text, Assert.Single(sent).Text);
        var incoming = await received;
        Assert.NotNull(incoming);
        Assert.Equal(text, incoming!.Text);
        var history = await b.Messaging.GetConversationAsync(a.Self.NodeId);
        Assert.Contains(history, message => message.Text == text);
    }

    [Fact]
    public async Task RecentEmojiStore_round_trips_the_last_16_in_order()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lanmessenger-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RecentEmojiStore(folder);
            for (var i = 0; i < 20; i++)
                await store.AddAsync($"#{i}");
            var recent = await store.LoadAsync();
            Assert.Equal(16, recent.Count);
            Assert.Equal("#19", recent[0]);   // newest first
            Assert.Equal("#4", recent[15]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task RecentEmojiStore_survives_a_corrupt_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lanmessenger-tests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "recent-emoji.json"), "{not json");
            var store = new RecentEmojiStore(folder);
            Assert.Empty(await store.LoadAsync());

            // And a later add overwrites the corrupt file and works again.
            await store.AddAsync("😀");
            Assert.Equal("😀", (await store.LoadAsync())[0]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

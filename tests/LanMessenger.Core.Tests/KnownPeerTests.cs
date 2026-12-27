using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.Core.Tests;

public sealed class KnownPeerTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("lm-known-peers-");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        try { _data.Delete(true); }
        catch (IOException) { }
    }

    private async Task<JsonKnownPeerStore> OpenAsync()
    {
        var store = new JsonKnownPeerStore(_data.FullName, _clock);
        await store.LoadAsync();
        return store;
    }

    private PeerInfo Peer(string name = "Bob", string host = "PC1") => new()
    {
        NodeId = "node-b", UserName = name, HostName = host, Os = "Windows", LastSeenUtc = _clock.GetUtcNow()
    };

    [Fact]
    public async Task A_seen_peer_is_there_after_a_restart()
    {
        await (await OpenAsync()).SeenAsync(Peer());

        var known = (await OpenAsync()).Find("node-b");

        Assert.NotNull(known);
        Assert.Equal(("Bob", "PC1", "Windows"), (known!.Name, known.HostName, known.Os));
        Assert.Equal(_clock.GetUtcNow(), known.LastSeenUtc);
    }

    [Fact]
    public async Task Heartbeats_do_not_write_the_file_each_time()
    {
        var store = await OpenAsync();
        await store.SeenAsync(Peer());
        File.Delete(store.FilePath);

        _clock.Advance(TimeSpan.FromSeconds(5));
        await store.SeenAsync(Peer());
        Assert.False(File.Exists(store.FilePath));

        await store.SeenAsync(Peer(), saveNow: true);
        Assert.True(File.Exists(store.FilePath));

        File.Delete(store.FilePath);
        _clock.Advance(TimeSpan.FromMinutes(5));
        await store.SeenAsync(Peer());
        Assert.True(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task The_previous_name_is_given_for_seven_days_also_after_a_restart()
    {
        var store = await OpenAsync();
        await store.SeenAsync(Peer());
        Assert.Null(store.FormerName("node-b"));

        await store.SeenAsync(Peer("Robert"));
        store = await OpenAsync();
        Assert.Equal("Robert", store.Find("node-b")!.Name);
        Assert.Equal("Bob", store.FormerName("node-b"));

        // A later heartbeat with the same name does not start the days again.
        _clock.Advance(TimeSpan.FromDays(6));
        await store.SeenAsync(Peer("Robert"));
        Assert.Equal("Bob", store.FormerName("node-b"));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Null(store.FormerName("node-b"));
    }

    [Fact]
    public async Task History_adds_missing_peers_and_keeps_known_ones()
    {
        var store = await OpenAsync();
        await store.SeenAsync(Peer("Robert"));

        await store.AddFromHistoryAsync([
            new HistoryPeer("node-b", "Bob", _clock.GetUtcNow().AddDays(-9)),
            new HistoryPeer("node-c", "Carol", _clock.GetUtcNow().AddDays(2))
        ]);

        store = await OpenAsync();
        Assert.Equal("Robert", store.Find("node-b")!.Name);
        Assert.Null(store.FormerName("node-b"));
        Assert.Equal("Carol", store.Find("node-c")!.Name);
        // The sender's clock was ahead: nobody was last seen in the future.
        Assert.Equal(_clock.GetUtcNow(), store.Find("node-c")!.LastSeenUtc);
    }

    [Fact]
    public async Task Hidden_is_saved_and_survives_heartbeats()
    {
        var store = await OpenAsync();
        await store.SeenAsync(Peer());
        await store.SetHiddenAsync("node-b", true);
        store = await OpenAsync();
        Assert.True(store.Find("node-b")!.Hidden);

        await store.SeenAsync(Peer(host: "PC2"));
        Assert.True(store.Find("node-b")!.Hidden);
        await store.SetHiddenAsync("node-b", false);
        Assert.False((await OpenAsync()).Find("node-b")!.Hidden);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[null, {\"NodeId\": null}, {\"Name\": \"x\"}]")]
    public async Task A_broken_file_starts_empty(string content)
    {
        var store = await OpenAsync();
        await File.WriteAllTextAsync(store.FilePath, content);

        store = await OpenAsync();

        Assert.Null(store.Find("node-b"));
        await store.SeenAsync(Peer());
        Assert.NotNull((await OpenAsync()).Find("node-b"));
    }
}

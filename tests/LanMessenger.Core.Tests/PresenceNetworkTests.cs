using System.Text;
using LanMessenger.Core.Discovery;
using LanMessenger.Core.Presence;
using LanMessenger.Core.Security;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.Core.Tests;

public class PresenceNetworkTests
{
    private sealed class FakeIdleTimeSource : IIdleTimeSource
    {
        public double? Seconds { get; set; }
        public double? GetSecondsSinceLastInput() => Seconds;
    }

    private static LanKeyAuthenticator Auth(string? key) => new(key);

    private static DiscoveryAnnouncement Announcement(string? status = null, string? signature = null) => new()
    {
        Type = "hello",
        NodeId = "node-a",
        UserName = "Alice",
        HostName = "host-a",
        HubPort = 24701,
        Addresses = ["127.0.0.1"],
        TimestampUnix = 1234,
        Status = status,
        StatusSignature = signature ?? ""
    };

    [Fact]
    public void Signed_status_round_trips_and_a_wrong_signature_drops_to_active()
    {
        var auth = Auth("secret");
        var status = PresenceStatusNames.ToWire(PresenceStatus.Busy);
        var timestamp = 1234;
        var signature = PresenceSigner.Sign("secret", "node-a", timestamp, status)!;

        var encoded = DiscoveryPacketCodec.Encode(Announcement(status, signature), auth);
        Assert.True(DiscoveryPacketCodec.TryDecode(encoded, auth, out var decoded));
        Assert.Equal(PresenceStatus.Busy, PresenceStatusNames.FromWire(decoded!.Status));

        var forged = DiscoveryPacketCodec.Encode(Announcement(status, signature),
            Auth("another-key"));
        Assert.True(DiscoveryPacketCodec.TryDecode(forged, Auth("another-key"), out var bad));
        Assert.Null(bad!.Status);
        Assert.Equal(PresenceStatus.Active, PresenceStatusNames.FromWire(bad.Status));

        var mangled = DiscoveryPacketCodec.Encode(Announcement(status, "%%%not-base64%%%"), auth);
        Assert.True(DiscoveryPacketCodec.TryDecode(mangled, auth, out var broken));
        Assert.Null(broken!.Status);
        Assert.Equal(PresenceStatus.Active, PresenceStatusNames.FromWire(broken.Status));
    }

    [Fact]
    public void Missing_unknown_and_unsigned_status_count_as_active()
    {
        var auth = Auth("secret");

        var missing = DiscoveryPacketCodec.Encode(Announcement(), auth);
        Assert.True(DiscoveryPacketCodec.TryDecode(missing, auth, out var none));
        Assert.Equal(PresenceStatus.Active, PresenceStatusNames.FromWire(none!.Status));

        // Unknown string signed with the real key still counts as Active.
        var unknownSignature = PresenceSigner.Sign("secret", "node-a", 1234, "Sleeping")!;
        var unknown = DiscoveryPacketCodec.Encode(Announcement("Sleeping", unknownSignature), auth);
        Assert.True(DiscoveryPacketCodec.TryDecode(unknown, auth, out var strange));
        Assert.Equal(PresenceStatus.Active, PresenceStatusNames.FromWire(strange!.Status));

        // Without a LAN key there is no signature to check; the status travels as sent.
        var plain = DiscoveryPacketCodec.Encode(Announcement(PresenceStatusNames.Busy), Auth(null));
        Assert.True(DiscoveryPacketCodec.TryDecode(plain, Auth(null), out var keyless));
        Assert.Equal(PresenceStatus.Busy, PresenceStatusNames.FromWire(keyless!.Status));

        // With a LAN key, a status with no signature at all is not trusted.
        var unsigned = DiscoveryPacketCodec.Encode(Announcement(PresenceStatusNames.Busy), auth);
        Assert.True(DiscoveryPacketCodec.TryDecode(unsigned, auth, out var rejected));
        Assert.Equal(PresenceStatus.Active, PresenceStatusNames.FromWire(rejected!.Status));
    }

    [Fact]
    public void Status_signature_is_bound_to_the_node_and_timestamp()
    {
        var status = PresenceStatusNames.Busy;
        var signature = PresenceSigner.Sign("secret", "node-a", 1234, status)!;
        Assert.True(PresenceSigner.Verify("secret", "node-a", 1234, status, signature));
        Assert.False(PresenceSigner.Verify("secret", "node-b", 1234, status, signature));
        Assert.False(PresenceSigner.Verify("secret", "node-a", 1235, status, signature));
        Assert.False(PresenceSigner.Verify("secret", "node-a", 1234, PresenceStatusNames.Idle, signature));
        Assert.False(PresenceSigner.Verify("secret", "node-a", 1234, status, "%%%"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("secret")]
    public async Task Status_travels_between_two_real_nodes(string? lanKey)
    {
        await using var cluster = new TestCluster();
        var a = await cluster.AddNodeAsync("Alice", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            lanKey: lanKey);
        var b = await cluster.AddNodeAsync("Bob", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            peers: [a], lanKey: lanKey);
        TestCluster.AnnounceTo(a, b);

        Assert.True(await TestCluster.WaitUntilAsync(() =>
            a.Peers.Find(b.Self.NodeId) is not null && b.Peers.Find(a.Self.NodeId) is not null),
            "the two nodes did not discover each other");
        Assert.Equal(PresenceStatus.Active, b.Peers.Find(a.Self.NodeId)!.Status);

        await a.SetPresenceModeAsync(PresenceMode.Busy);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
                b.Peers.Find(a.Self.NodeId)?.Status == PresenceStatus.Busy),
            "Busy did not reach the peer");

        // The heartbeat keeps carrying the same status; ask for a fresh announcement and check it
        // still arrives signed (with a key) and decoded as Busy.
        await a.Discovery.ReCheckAsync(a.Peers.Find(b.Self.NodeId)!);
        Assert.Equal(PresenceStatus.Busy, b.Peers.Find(a.Self.NodeId)?.Status);

        await a.SetPresenceModeAsync(PresenceMode.Automatic);
        Assert.True(await TestCluster.WaitUntilAsync(() =>
                b.Peers.Find(a.Self.NodeId)?.Status == PresenceStatus.Active),
            "returning to Automatic did not reach the peer");
    }

    [Fact]
    public async Task Automatic_status_goes_idle_and_back_with_the_injected_clock()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var idle = new FakeIdleTimeSource { Seconds = 0 };
        var node = await cluster.AddNodeAsync("Dana", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, idleTimeSource: idle);
        Assert.Equal(PresenceStatus.Active, node.Discovery.SelfStatus);

        idle.Seconds = 299;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PresenceStatus.Active, node.Discovery.SelfStatus);

        idle.Seconds = 300;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PresenceStatus.Idle, node.Discovery.SelfStatus);
        Assert.Equal(PresenceStatus.Idle, node.Self.Status);

        idle.Seconds = 0;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PresenceStatus.Active, node.Discovery.SelfStatus);
        Assert.Equal(PresenceStatus.Active, node.Self.Status);
    }

    [Fact]
    public void Windows_idle_time_is_right_when_the_system_counter_starts_again()
    {
        Assert.Equal(5, SystemIdleTimeSource.WindowsIdleSeconds(10_000, 5_000));
        // The last input was 2 s before the 32-bit counter started again, and it is now 1 s after.
        Assert.Equal(3, SystemIdleTimeSource.WindowsIdleSeconds(1_000, unchecked(0u - 2_000)));
        // An input that arrives between the two calls is newer than "now".
        Assert.Equal(0, SystemIdleTimeSource.WindowsIdleSeconds(1_000, 1_016));
    }

    private sealed class BrokenIdleTimeSource : IIdleTimeSource
    {
        public double? GetSecondsSinceLastInput() => throw new EntryPointNotFoundException();
    }

    [Fact]
    public async Task A_broken_idle_source_does_not_stop_the_start_and_stays_active()
    {
        await using var cluster = new TestCluster();
        var node = await cluster.AddNodeAsync("Dana", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            idleTimeSource: new BrokenIdleTimeSource());
        Assert.Equal(PresenceStatus.Active, node.Self.Status);
        await node.SetPresenceModeAsync(PresenceMode.Busy);
        Assert.Equal(PresenceStatus.Busy, node.Self.Status);
    }

    [Fact]
    public async Task Without_an_idle_source_automatic_stays_active()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var node = await cluster.AddNodeAsync("Dana", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock);
        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(PresenceStatus.Active, node.Discovery.SelfStatus);
    }

    [Fact]
    public async Task Manual_status_is_never_overridden_by_idle()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var idle = new FakeIdleTimeSource { Seconds = 0 };
        var node = await cluster.AddNodeAsync("Dana", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, idleTimeSource: idle);

        await node.SetPresenceModeAsync(PresenceMode.Busy);
        idle.Seconds = 10_000;
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(PresenceStatus.Busy, node.Discovery.SelfStatus);
        Assert.Equal(PresenceMode.Busy, node.PresenceMode);

        await node.SetPresenceModeAsync(PresenceMode.Idle);
        idle.Seconds = 0;
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(PresenceStatus.Idle, node.Discovery.SelfStatus);

        // Back to Automatic: the idle source decides straight away.
        idle.Seconds = 400;
        await node.SetPresenceModeAsync(PresenceMode.Automatic);
        Assert.Equal(PresenceStatus.Idle, node.Discovery.SelfStatus);

        // Active is a manual status too, so no input timer changes it.
        await node.SetPresenceModeAsync(PresenceMode.Active);
        idle.Seconds = 400;
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(PresenceStatus.Active, node.Discovery.SelfStatus);
    }

    [Fact]
    public async Task Setting_from_settings_clears_a_status_picked_in_the_header()
    {
        await using var cluster = new TestCluster();
        var clock = new FakeTimeProvider();
        var idle = new FakeIdleTimeSource { Seconds = 0 };
        var node = await cluster.AddNodeAsync("Dana", TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(),
            timeProvider: clock, idleTimeSource: idle);
        await node.SetPresenceModeAsync(PresenceMode.Busy);
        Assert.Equal(PresenceStatus.Busy, node.Discovery.SelfStatus);

        var old = node.Settings;
        var settings = new AppSettings
        {
            UserName = old.UserName,
            GroupName = old.GroupName,
            HubPort = old.HubPort,
            DiscoveryPort = old.DiscoveryPort,
            DownloadDirectory = old.DownloadDirectory,
            LanKey = old.LanKey,
            PresenceMode = PresenceMode.Automatic,
            Theme = old.Theme,
            EnableBroadcast = old.EnableBroadcast,
            ShowMessagePopups = old.ShowMessagePopups,
            MinimizeToTray = old.MinimizeToTray,
            OfferLifetimeHours = old.OfferLifetimeHours,
            CheckForUpdates = old.CheckForUpdates,
            SettingsVersion = old.SettingsVersion
        };
        await node.SaveSettingsAsync(settings);
        idle.Seconds = 400;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PresenceStatus.Idle, node.Discovery.SelfStatus);
    }
}

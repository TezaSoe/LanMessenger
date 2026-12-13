using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Messenger.Core.Models;
using Messenger.Core.Networking;
using Messenger.Core.Security;
using Xunit;

namespace Messenger.Core.Tests;

public class HubConnectionPoolTests
{
    private sealed class FakeConnection : IPeerConnection
    {
        public FakeConnection(HubConnectionState state) => State = state;

        public HubConnectionState State { get; set; }
        public bool Disposed { get; private set; }

        public Task StartAsync(CancellationToken ct = default)
        {
            State = HubConnectionState.Connected;
            return Task.CompletedTask;
        }

        public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) =>
            State == HubConnectionState.Connected
                ? Task.CompletedTask
                : throw new InvalidOperationException(
                    "The 'InvokeCoreAsync' method cannot be called if the connection is not active");

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            State = HubConnectionState.Disconnected;
            return ValueTask.CompletedTask;
        }
    }

    private static PeerInfo Peer() => new()
    {
        NodeId = "peer-1",
        UserName = "Peer",
        HostName = "host",
        HubPort = 2426,
        Addresses = ["127.0.0.1"],
        LastSeenUtc = DateTimeOffset.UtcNow
    };

    [Fact]
    public async Task GetAsync_replaces_a_connection_stuck_in_reconnecting()
    {
        var dir = Path.Combine(Path.GetTempPath(), "messenger-pool-" + Guid.NewGuid().ToString("N"));
        var identity = NodeIdentity.LoadOrCreate(dir);
        var pool = new HubConnectionPool(identity, new LanKeyAuthenticator(null), NullLogger<HubConnectionPool>.Instance);
        var built = new List<FakeConnection>();
        pool.ConnectFactory = _ =>
        {
            var connection = new FakeConnection(HubConnectionState.Disconnected);
            built.Add(connection);
            return connection;
        };

        var peer = Peer();
        var live = Assert.IsType<FakeConnection>(await pool.GetAsync(peer));
        await live.InvokeAsync("DeliverMessage", [new object()]);

        // The hub goes away mid-session; the client drops into automatic reconnect.
        live.State = HubConnectionState.Reconnecting;
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => live.InvokeAsync("DeliverMessage", [new object()]));

        var replacement = await pool.GetAsync(peer);

        Assert.NotSame(live, replacement);
        Assert.Equal(HubConnectionState.Connected, replacement.State);
        await replacement.InvokeAsync("DeliverMessage", [new object()]);
        Assert.True(live.Disposed);
        Assert.Equal(2, built.Count);

        await pool.DisposeAsync();
    }

    [Fact]
    public async Task GetAsync_reuses_a_live_connection()
    {
        var dir = Path.Combine(Path.GetTempPath(), "messenger-pool-" + Guid.NewGuid().ToString("N"));
        var identity = NodeIdentity.LoadOrCreate(dir);
        var pool = new HubConnectionPool(identity, new LanKeyAuthenticator(null), NullLogger<HubConnectionPool>.Instance);
        var built = 0;
        pool.ConnectFactory = _ =>
        {
            built++;
            return new FakeConnection(HubConnectionState.Disconnected);
        };

        var peer = Peer();
        var first = await pool.GetAsync(peer);
        var second = await pool.GetAsync(peer);

        Assert.Same(first, second);
        Assert.Equal(1, built);

        await pool.DisposeAsync();
    }
}

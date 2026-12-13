using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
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

    /// <summary>A connection whose handshake never answers, like a peer that is off or firewalled.</summary>
    private sealed class UnresponsiveConnection : IPeerConnection
    {
        public HubConnectionState State => HubConnectionState.Connecting;
        public bool Disposed { get; private set; }

        public Task StartAsync(CancellationToken ct = default)
        {
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => cancelled.TrySetCanceled(ct));
            return cancelled.Task;
        }

        public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) =>
            throw new InvalidOperationException("never connected");

        public ValueTask DisposeAsync()
        {
            Disposed = true;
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

    private static HubConnectionPool NewPool(string dirSuffix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "messenger-pool-" + dirSuffix);
        var identity = NodeIdentity.LoadOrCreate(dir);
        return new HubConnectionPool(
            identity,
            new LanKeyAuthenticator(null),
            new MessengerOptions(),
            NullLogger<HubConnectionPool>.Instance);
    }

    [Fact]
    public async Task GetAsync_replaces_a_connection_stuck_in_reconnecting()
    {
        var pool = NewPool(Guid.NewGuid().ToString("N"));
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
        var pool = NewPool(Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task GetAsync_abandons_a_connect_that_outlives_ConnectTimeout()
    {
        var clock = new FakeTimeProvider();
        var options = new MessengerOptions
        {
            TimeProvider = clock,
            ConnectTimeout = TimeSpan.FromSeconds(3)
        };
        var identity = NodeIdentity.LoadOrCreate(
            Path.Combine(Path.GetTempPath(), "messenger-pool-" + Guid.NewGuid().ToString("N")));
        var pool = new HubConnectionPool(
            identity, new LanKeyAuthenticator(null), options, NullLogger<HubConnectionPool>.Instance);
        var unreachable = new UnresponsiveConnection();
        pool.ConnectFactory = _ => unreachable;

        var attempt = pool.GetAsync(Peer());
        Assert.False(attempt.IsCompleted);

        clock.Advance(options.ConnectTimeout);

        var error = await Record.ExceptionAsync(() => attempt.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsType<TimeoutException>(error);
        Assert.True(unreachable.Disposed, "the abandoned connection must be closed");
        Assert.Contains("timed out", error.Message, StringComparison.OrdinalIgnoreCase);

        // The failed attempt left nothing behind: the next call dials afresh and succeeds.
        pool.ConnectFactory = _ => new FakeConnection(HubConnectionState.Disconnected);
        var live = await pool.GetAsync(Peer());
        Assert.Equal(HubConnectionState.Connected, live.State);

        await pool.DisposeAsync();
    }
}

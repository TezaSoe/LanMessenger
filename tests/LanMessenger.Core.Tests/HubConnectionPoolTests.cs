using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Security;
using Xunit;

namespace LanMessenger.Core.Tests;

public class HubConnectionPoolTests
{
    private sealed class FakeConnection : IPeerConnection
    {
        public FakeConnection(HubConnectionState state) => State = state;

        public HubConnectionState State { get; set; }
        public event EventHandler? Closed;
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
        public event EventHandler? Closed;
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

    /// <summary>
    /// A hub that answers the handshake and then aborts the connection at once, which is what this
    /// messenger's hub does when it rejects a peer (for example on clock skew). StartAsync succeeds,
    /// so a pool that trusts it hands out a dead connection.
    /// </summary>
    private sealed class ClosesAfterHandshakeConnection : IPeerConnection
    {
        public HubConnectionState State { get; private set; } = HubConnectionState.Disconnected;
        public event EventHandler? Closed;
        public bool Disposed { get; private set; }

        public Task StartAsync(CancellationToken ct = default)
        {
            State = HubConnectionState.Connected;     // negotiate 200, /hub 101 ...
            State = HubConnectionState.Disconnected;  // ... then the server closes it
            return Task.CompletedTask;
        }

        public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) =>
            throw new InvalidOperationException(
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
    public async Task GetAsync_does_not_return_a_connection_closed_right_after_the_handshake()
    {
        var pool = NewPool(Guid.NewGuid().ToString("N"));
        var rejected = new ClosesAfterHandshakeConnection();
        var live = new FakeConnection(HubConnectionState.Disconnected);
        var built = 0;
        pool.ConnectFactory = _ => ++built == 1 ? rejected : live;

        var connection = await pool.GetAsync(Peer());

        Assert.Same(live, connection);
        Assert.Equal(HubConnectionState.Connected, connection.State);
        Assert.True(rejected.Disposed, "the connection the peer closed must be disposed, not reused");
        Assert.Equal(2, built);

        // The pooled connection is the live one, so the next send does not hit a dead connection.
        var again = await pool.GetAsync(Peer());
        Assert.Same(live, again);
        await again.InvokeAsync("DeliverMessage", [new object()]);

        await pool.DisposeAsync();
    }

    [Fact]
    public async Task GetAsync_gives_up_when_every_connection_is_closed_right_after_the_handshake()
    {
        var pool = NewPool(Guid.NewGuid().ToString("N"));
        var built = new List<ClosesAfterHandshakeConnection>();
        pool.ConnectFactory = _ =>
        {
            var connection = new ClosesAfterHandshakeConnection();
            built.Add(connection);
            return connection;
        };

        var error = await Record.ExceptionAsync(() => pool.GetAsync(Peer()));

        Assert.IsType<PeerConnectionClosedException>(error);
        Assert.Contains("right after the handshake", error.Message);
        Assert.Equal(2, built.Count);
        Assert.All(built, connection => Assert.True(connection.Disposed, "every dead connection must be disposed"));

        // Nothing dead is left in the pool: the next call dials again instead of reusing one.
        await Assert.ThrowsAsync<PeerConnectionClosedException>(() => pool.GetAsync(Peer()));
        Assert.Equal(4, built.Count);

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

    /// <summary>A connection whose handshake the test finishes; being disposed before that cancels it.</summary>
    private sealed class SlowConnection : IPeerConnection
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public HubConnectionState State { get; private set; } = HubConnectionState.Disconnected;
        public event EventHandler? Closed { add { } remove { } }

        public Task StartAsync(CancellationToken ct = default)
        {
            State = HubConnectionState.Connecting;
            return _started.Task;
        }

        public void FinishHandshake()
        {
            State = HubConnectionState.Connected;
            _started.TrySetResult();
        }

        public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            State = HubConnectionState.Disconnected;
            _started.TrySetCanceled();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Two_callers_at_the_same_time_share_the_connection_being_opened()
    {
        var pool = NewPool(Guid.NewGuid().ToString("N"));
        var built = new List<SlowConnection>();
        pool.ConnectFactory = _ =>
        {
            built.Add(new SlowConnection());
            return built[^1];
        };

        var first = pool.GetAsync(Peer());
        var second = pool.GetAsync(Peer());
        built[0].FinishHandshake();

        Assert.Same(await first, await second);
        Assert.Single(built);
        await pool.DisposeAsync();
    }

    [Fact]
    public async Task A_peer_that_does_not_answer_holds_up_nobody_else()
    {
        var pool = NewPool(Guid.NewGuid().ToString("N"));
        pool.ConnectFactory = peer => peer.NodeId == "peer-1"
            ? new UnresponsiveConnection()
            : new FakeConnection(HubConnectionState.Disconnected);
        using var stop = new CancellationTokenSource();
        var silent = pool.GetAsync(Peer(), stop.Token);

        var other = new PeerInfo
        {
            NodeId = "peer-2", UserName = "Other", HostName = "host", HubPort = 1, Addresses = ["127.0.0.1"],
            LastSeenUtc = DateTimeOffset.UtcNow
        };
        await pool.GetAsync(other).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(silent.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => silent);
        await pool.DisposeAsync();
    }
}

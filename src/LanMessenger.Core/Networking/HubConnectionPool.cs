using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Models;
using LanMessenger.Core.Security;

namespace LanMessenger.Core.Networking;

public sealed class HubConnectionPool : IAsyncDisposable
{
    /// <summary>A peer's hub connection closed cleanly; receivers use it to re-check the peer.</summary>
    public event Func<string, Task>? PeerConnectionClosed;
    private readonly ConcurrentDictionary<string, IPeerConnection> _connections = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly NodeIdentity _identity;
    private readonly LanKeyAuthenticator _auth;
    private readonly MessengerOptions _options;
    private readonly ILogger<HubConnectionPool> _logger;
    private bool _disposed;

    /// <summary>How many times a connection that dies right after the handshake is rebuilt.</summary>
    private const int ConnectAttempts = 2;

    public HubConnectionPool(
        NodeIdentity identity,
        LanKeyAuthenticator auth,
        MessengerOptions options,
        ILogger<HubConnectionPool> logger)
    {
        _identity = identity;
        _auth = auth;
        _options = options;
        _logger = logger;
    }

    /// <summary>Replaces the SignalR connection factory; tests inject fake connections.</summary>
    internal Func<PeerInfo, IPeerConnection>? ConnectFactory { get; set; }

    public async Task<IPeerConnection> GetAsync(PeerInfo peer, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connections.TryGetValue(peer.NodeId, out var existing))
        {
            // Only a live connection can carry a message. A connecting or reconnecting one
            // throws InvalidOperationException on InvokeAsync, so it has to be replaced.
            if (existing.State == HubConnectionState.Connected)
                return existing;
            _connections.TryRemove(peer.NodeId, out _);
            await existing.DisposeAsync().ConfigureAwait(false);
        }

        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                if (_connections.TryGetValue(peer.NodeId, out existing) &&
                    existing.State is HubConnectionState.Connected)
                    return existing;

                var connection = Build(peer);
                _connections[peer.NodeId] = connection;
                // A cleanly closed connection is a hint the peer may have quit: let the registry
                // re-check it (the peer is only removed if the heartbeat expiry also agrees).
                connection.Closed += async (_, _) =>
                {
                    _logger.LogInformation("Peer {NodeId}'s hub connection closed cleanly; re-checking it", peer.NodeId);
                    if (PeerConnectionClosed is { } handler)
                        await handler(peer.NodeId).ConfigureAwait(false);
                };
                try
                {
                    await StartAsync(connection, peer, ct).ConfigureAwait(false);

                    // StartAsync only proves the handshake completed. A hub that aborts right after it
                    // (for example because it rejected us) leaves the connection closed, and invoking
                    // on that throws "InvokeCoreAsync cannot be called if the connection is not active".
                    if (connection.State == HubConnectionState.Connected)
                        return connection;

                    _logger.LogWarning(
                        "Peer {NodeId} closed the connection right after the handshake (state {State}); reconnecting",
                        peer.NodeId, connection.State);
                }
                catch
                {
                    _connections.TryRemove(peer.NodeId, out _);
                    await connection.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                _connections.TryRemove(peer.NodeId, out _);
                await connection.DisposeAsync().ConfigureAwait(false);

                if (attempt >= ConnectAttempts)
                    throw new PeerConnectionClosedException(
                        $"Peer {peer.NodeId} closed the connection right after the handshake.");
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task StartAsync(IPeerConnection connection, PeerInfo peer, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(_options.ConnectTimeout, _options.TimeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            await connection.StartAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Connecting to peer {peer.NodeId} timed out after {_options.ConnectTimeout}.");
        }
    }

    private IPeerConnection Build(PeerInfo peer)
    {
        if (ConnectFactory is { } factory)
            return factory(peer);

        var address = ChooseAddress(peer);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = Uri.EscapeDataString(_auth.BuildConnectionSignature(_identity.NodeId, ts));
        var url = $"http://{address}:{peer.HubPort}/hub?nodeId={Uri.EscapeDataString(_identity.NodeId)}&ts={ts}&sig={sig}";

        var hub = new HubConnectionBuilder()
            .WithUrl(url, options => options.HttpMessageHandlerFactory = _ => new SocketsHttpHandler { UseProxy = false })
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)])
            .Build();
        return new SignalRPeerConnection(hub);
    }

    private static string ChooseAddress(PeerInfo peer) =>
        NetworkAddresses.BestPeerAddress(peer.Addresses) ?? peer.PrimaryAddress;

    public async Task DropAsync(string nodeId)
    {
        if (_connections.TryRemove(nodeId, out var connection))
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogDebug(ex, "Dropping connection to {NodeId} failed", nodeId); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        foreach (var connection in _connections.Values)
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); }
            catch { /* shutdown */ }
        }
        _connections.Clear();
        _connectGate.Dispose();
    }
}

/// <summary>The handshake completed but the peer closed the connection instead of staying connected.</summary>
public sealed class PeerConnectionClosedException(string message) : Exception(message);

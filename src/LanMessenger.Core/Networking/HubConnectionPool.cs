using System.Collections.Concurrent;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Http.Connections;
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
    /// <summary>One gate per peer: a peer that does not answer must not hold up messages to the others.</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _connectGates = new(StringComparer.Ordinal);
    private readonly SecureConnector _connector;
    private readonly MessengerOptions _options;
    private readonly ILogger<HubConnectionPool> _logger;
    private bool _disposed;

    /// <summary>How many times a connection that dies right after the handshake is rebuilt.</summary>
    private const int ConnectAttempts = 2;

    public HubConnectionPool(
        SecureConnector connector,
        MessengerOptions options,
        ILogger<HubConnectionPool> logger)
    {
        _connector = connector;
        _options = options;
        _logger = logger;
    }

    /// <summary>Replaces the SignalR connection factory; tests inject fake connections.</summary>
    internal Func<PeerInfo, IPeerConnection>? ConnectFactory { get; set; }

    public async Task<IPeerConnection> GetAsync(PeerInfo peer, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connections.TryGetValue(peer.NodeId, out var existing) && existing.State == HubConnectionState.Connected)
            return existing;

        var gate = _connectGates.GetOrAdd(peer.NodeId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                // Only a live connection can carry a message. A reconnecting one throws
                // InvalidOperationException on InvokeAsync, so it has to be replaced. Only behind the
                // gate: outside it, this could be the connection another caller is opening right now.
                if (_connections.TryGetValue(peer.NodeId, out existing))
                {
                    if (existing.State == HubConnectionState.Connected)
                        return existing;
                    _connections.TryRemove(peer.NodeId, out _);
                    await existing.DisposeAsync().ConfigureAwait(false);
                }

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
            gate.Release();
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
        catch (Exception ex) when (ex is not PeerRefusedException && PeerRefusedException.In(ex) is { } refused)
        {
            throw refused;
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

        var hub = new HubConnectionBuilder()
            .WithUrl(SecureConnector.UrlFor(peer.NodeId, "/hub"), HttpTransportType.WebSockets, options =>
            {
                // One connection and one check: nothing to negotiate when only WebSockets are allowed.
                options.SkipNegotiation = true;
                options.WebSocketFactory = async (context, ct) =>
                {
                    using var invoker = new HttpMessageInvoker(_connector.CreateHandler(_ => peer));
                    var socket = new ClientWebSocket();
                    try
                    {
                        await socket.ConnectAsync(context.Uri, invoker, ct).ConfigureAwait(false);
                        return socket;
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                };
            })
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)])
            .Build();
        return new SignalRPeerConnection(hub);
    }

    /// <summary>Whether a live connection exists, without opening one.</summary>
    public bool IsConnected(string nodeId) =>
        _connections.TryGetValue(nodeId, out var connection) && connection.State == HubConnectionState.Connected;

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
    }
}

/// <summary>The handshake completed but the peer closed the connection instead of staying connected.</summary>
public sealed class PeerConnectionClosedException(string message) : Exception(message);

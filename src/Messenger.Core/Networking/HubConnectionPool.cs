using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Messenger.Core.Models;
using Messenger.Core.Security;

namespace Messenger.Core.Networking;

public sealed class HubConnectionPool : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, HubConnection> _connections = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly NodeIdentity _identity;
    private readonly LanKeyAuthenticator _auth;
    private readonly ILogger<HubConnectionPool> _logger;
    private bool _disposed;

    public HubConnectionPool(NodeIdentity identity, LanKeyAuthenticator auth, ILogger<HubConnectionPool> logger)
    {
        _identity = identity;
        _auth = auth;
        _logger = logger;
    }

    public async Task<HubConnection> GetAsync(PeerInfo peer, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connections.TryGetValue(peer.NodeId, out var existing))
        {
            if (existing.State == HubConnectionState.Connected)
                return existing;
            if (existing.State is HubConnectionState.Connecting or HubConnectionState.Reconnecting)
                return existing;
            _connections.TryRemove(peer.NodeId, out _);
            await existing.DisposeAsync().ConfigureAwait(false);
        }

        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_connections.TryGetValue(peer.NodeId, out existing) &&
                existing.State is HubConnectionState.Connected)
                return existing;

            var connection = Build(peer);
            _connections[peer.NodeId] = connection;
            try
            {
                await connection.StartAsync(ct).ConfigureAwait(false);
                return connection;
            }
            catch
            {
                _connections.TryRemove(peer.NodeId, out _);
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private HubConnection Build(PeerInfo peer)
    {
        var address = ChooseAddress(peer);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = Uri.EscapeDataString(_auth.BuildConnectionSignature(_identity.NodeId, ts));
        var url = $"http://{address}:{peer.HubPort}/hub?nodeId={Uri.EscapeDataString(_identity.NodeId)}&ts={ts}&sig={sig}";

        return new HubConnectionBuilder()
            .WithUrl(url)
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)])
            .Build();
    }

    private static string ChooseAddress(PeerInfo peer)
    {
        foreach (var raw in peer.Addresses)
        {
            if (IPAddress.TryParse(raw, out var ip) &&
                ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                return ip.ToString();
        }
        return peer.PrimaryAddress;
    }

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

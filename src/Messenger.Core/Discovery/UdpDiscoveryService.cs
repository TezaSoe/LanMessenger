using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Messenger.Core.Models;
using Messenger.Core.Networking;
using Messenger.Core.Peers;
using Messenger.Core.Security;

namespace Messenger.Core.Discovery;

/// <summary>
/// UDP discovery on the configured port: HELLO / HEARTBEAT / HELLO_ACK / BYE.
/// No global discovery server is involved; every node both listens and announces.
/// </summary>
public sealed class UdpDiscoveryService : IAsyncDisposable
{
    private readonly MessengerOptions _options;
    private readonly PeerRegistry _peers;
    private readonly LanKeyAuthenticator _auth;
    private readonly NodeIdentity _identity;
    private readonly ILogger<UdpDiscoveryService> _logger;

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Socket? _socket;
    private Task? _receiveLoop;
    private Task? _heartbeatLoop;
    private Task? _expiryLoop;

    public UdpDiscoveryService(MessengerOptions options, PeerRegistry peers, LanKeyAuthenticator auth,
        NodeIdentity identity, ILogger<UdpDiscoveryService> logger)
    {
        _options = options;
        _peers = peers;
        _auth = auth;
        _identity = identity;
        _logger = logger;
    }

    public event EventHandler<PeerInfo>? PeerSeen;

    public Task StartAsync(CancellationToken ct = default)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.EnableBroadcast = true;
        socket.Bind(new IPEndPoint(IPAddress.Any, _options.DiscoveryPort));
        _socket = socket;

        _receiveLoop = Task.Run(() => ReceiveLoopAsync(socket, _cts.Token));
        _heartbeatLoop = Task.Run(() => HeartbeatLoopAsync(_cts.Token));
        _expiryLoop = Task.Run(() => ExpiryLoopAsync(_cts.Token));

        _ = SendAsync("hello", null, CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_socket is null)
            return;
        try
        {
            await SendAsync("bye", null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "BYE could not be sent");
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        _socket.Close();
        foreach (var loop in new[] { _receiveLoop, _heartbeatLoop, _expiryLoop })
        {
            if (loop is null)
                continue;
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }
        _peers.Expire(DateTimeOffset.MaxValue);
    }

    public async Task SendAsync(string type, IEnumerable<IPEndPoint>? unicast, CancellationToken ct)
    {
        var socket = _socket;
        if (socket is null)
            return;

        var announcement = new DiscoveryAnnouncement
        {
            Type = type,
            NodeId = _identity.NodeId,
            UserName = _options.UserName,
            HostName = PlatformInfo.HostName,
            GroupName = _options.GroupName,
            Os = PlatformInfo.OsName,
            HubPort = _options.HubPort,
            AppVersion = _options.AppVersion,
            Addresses = NetworkAddresses.LocalIPv4(),
            TimestampUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };

        var bytes = DiscoveryPacketCodec.Encode(announcement, _auth);
        var targets = new List<IPEndPoint>();
        if (unicast is not null)
            targets.AddRange(unicast);
        else if (type != "hello_ack")
        {
            if (_options.EnableBroadcast)
                foreach (var broadcast in NetworkAddresses.BroadcastAddresses())
                    targets.Add(new IPEndPoint(broadcast, _options.DiscoveryPort));
            foreach (var manual in _options.UnicastTargets)
            {
                if (TryParseEndpoint(manual, out var endpoint))
                    targets.Add(endpoint.Port == 0 ? new IPEndPoint(endpoint.Address, _options.DiscoveryPort) : endpoint);
            }
        }

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var target in targets.DistinctBy(t => t.ToString()))
            {
                try
                {
                    await socket.SendToAsync(bytes, SocketFlags.None, target, ct).ConfigureAwait(false);
                }
                catch (SocketException ex)
                {
                    _logger.LogDebug(ex, "Discovery send to {Target} failed", target);
                }
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(Socket socket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, remote, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException ex)
            {
                _logger.LogDebug(ex, "Discovery receive failed");
                continue;
            }

            if (!DiscoveryPacketCodec.TryDecode(buffer.AsSpan(0, result.ReceivedBytes), _auth, out var packet))
                continue;

            if (packet.NodeId == _identity.NodeId ||
                !string.Equals(packet.GroupName, _options.GroupName, StringComparison.OrdinalIgnoreCase))
                continue;

            var remoteIp = ((IPEndPoint)result.RemoteEndPoint).Address;

            if (packet.Type == "bye")
            {
                _peers.Remove(packet.NodeId);
                continue;
            }

            var addresses = new List<string> { remoteIp.ToString() };
            foreach (var address in packet.Addresses)
            {
                if (IPAddress.TryParse(address, out _) && !addresses.Contains(address))
                    addresses.Add(address);
            }

            var peer = new PeerInfo
            {
                NodeId = packet.NodeId,
                UserName = packet.UserName,
                HostName = packet.HostName,
                GroupName = packet.GroupName,
                Os = packet.Os,
                HubPort = packet.HubPort,
                AppVersion = packet.AppVersion,
                Addresses = addresses,
                LastSeenUtc = _options.TimeProvider.GetUtcNow(),
                ClockSkewSeconds = packet.TimestampUnix - _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds()
            };

            _peers.Upsert(peer);
            PeerSeen?.Invoke(this, peer);

            if (packet.Type == "hello" && _peers.Find(packet.NodeId) is not null)
                _ = SendAsync("hello_ack", [new IPEndPoint(remoteIp, ((IPEndPoint)result.RemoteEndPoint).Port)], CancellationToken.None);
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_options.HeartbeatInterval, _options.TimeProvider);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try { await SendAsync("heartbeat", null, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _logger.LogDebug(ex, "Heartbeat failed"); }
        }
    }

    private async Task ExpiryLoopAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(500, _options.PeerTimeout.TotalMilliseconds / 5));
        using var timer = new PeriodicTimer(interval, _options.TimeProvider);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            foreach (var peer in _peers.Expire(_options.TimeProvider.GetUtcNow() - _options.PeerTimeout))
                _logger.LogInformation("Peer {Node} ({Name}) timed out", peer.NodeId, peer.UserName);
        }
    }

    public static bool TryParseEndpoint(string value, out IPEndPoint endpoint)
    {
        endpoint = null!;
        var parts = value.Split(':');
        if (parts.Length == 2 && IPAddress.TryParse(parts[0], out var ip) && int.TryParse(parts[1], out var port))
        {
            endpoint = new IPEndPoint(ip, port);
            return true;
        }
        if (parts.Length == 1 && IPAddress.TryParse(parts[0], out ip))
        {
            endpoint = new IPEndPoint(ip, 0);
            return true;
        }
        return false;
    }

    private bool _disposed;

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
        _sendLock.Dispose();
    }
}

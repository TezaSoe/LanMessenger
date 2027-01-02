using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Presence;
using LanMessenger.Core.Security;

namespace LanMessenger.Core.Discovery;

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
    private CancellationTokenSource _cts = new();
    private Socket? _socket;
    private Task? _receiveLoop;
    private Task? _heartbeatLoop;
    private Task? _expiryLoop;
    private IReadOnlyList<string> _localAddresses = [];
    private int _stopped;
    private PresenceStatus _selfStatus = PresenceStatus.Active;

    /// <summary>The presence this node announces. A change is announced at once, without a restart.</summary>
    public PresenceStatus SelfStatus
    {
        get => _selfStatus;
        set
        {
            if (_selfStatus == value)
                return;
            _selfStatus = value;
            _ = SendAsync("hello", null, CancellationToken.None);
        }
    }

    public UdpDiscoveryService(MessengerOptions options, PeerRegistry peers, LanKeyAuthenticator auth,
        NodeIdentity identity, ILogger<UdpDiscoveryService> logger)
    {
        _options = options;
        _peers = peers;
        _auth = auth;
        _identity = identity;
        _logger = logger;
    }

    private const int ByeBurstCount = 3;
    private static readonly TimeSpan ByeBurstGap = TimeSpan.FromMilliseconds(50);

    public event EventHandler<PeerInfo>? PeerSeen;

    public Task StartAsync(CancellationToken ct = default)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.EnableBroadcast = true;
            socket.Bind(new IPEndPoint(IPAddress.Any, _options.DiscoveryPort));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        if (_cts.IsCancellationRequested)
        {
            // Started again after a pause.
            _cts.Dispose();
            _cts = new CancellationTokenSource();
        }
        _socket = socket;
        // Enumerated once, at startup: quitting must not touch the network stack to build a packet.
        _localAddresses = NetworkAddresses.LocalIPv4();

        _receiveLoop = Task.Run(() => ReceiveLoopAsync(socket, _cts.Token));
        _heartbeatLoop = Task.Run(() => HeartbeatLoopAsync(_cts.Token));
        _expiryLoop = Task.Run(() => ExpiryLoopAsync(_cts.Token));

        _ = SendAsync("hello", null, CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var socket = _socket;
        if (socket is null || Interlocked.Exchange(ref _stopped, 1) == 1)
            return;
        await CloseAsync(socket, "Shutdown").ConfigureAwait(false);
    }

    /// <summary>
    /// Leaves the network like <see cref="StopAsync"/>, farewell included, but <see cref="StartAsync"/>
    /// may follow. Not safe against a concurrent start: MessengerNode calls both from one loop.
    /// </summary>
    public Task PauseAsync() => _socket is { } socket ? CloseAsync(socket, "Session") : Task.CompletedTask;

    private async Task CloseAsync(Socket socket, string reason)
    {
        // Order matters for a clean quit: timers first (no heartbeat after the farewell), then a
        // short burst of BYEs on every broadcast address (a single UDP datagram is best-effort: one
        // lost packet used to leave peers showing us online until the heartbeat expiry), then the
        // socket and loops. The whole farewell is bounded so exit is never noticeably delayed.
        _logger.LogInformation("{Reason}: discovery stopping; cancelling heartbeat and expiry timers", reason);
        await _cts.CancelAsync().ConfigureAwait(false);

        _logger.LogInformation("{Reason}: sending BYE burst ({Count}, {Timeout} total)", reason, ByeBurstCount, _options.ByeTimeout);
        var bye = CreateAnnouncement("bye");
        using (var byeCts = new CancellationTokenSource(_options.ByeTimeout))
        {
            try
            {
                for (var attempt = 1; attempt <= ByeBurstCount; attempt++)
                {
                    if (byeCts.Token.IsCancellationRequested)
                        break;
                    await SendAnnouncementAsync(bye, null, byeCts.Token).ConfigureAwait(false);
                    _logger.LogInformation("{Reason}: BYE {Attempt}/{Count} sent", reason, attempt, ByeBurstCount);
                    if (attempt < ByeBurstCount)
                        await Task.Delay(ByeBurstGap, byeCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("{Reason}: BYE burst stopped early (timeout {Timeout})", reason, _options.ByeTimeout);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "{Reason}: BYE could not be sent", reason);
            }
        }

        _socket = null;
        socket.Close();
        _logger.LogInformation("{Reason}: discovery socket closed", reason);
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
        _logger.LogInformation("{Reason}: discovery stopped", reason);
    }

    public Task SendAsync(string type, IEnumerable<IPEndPoint>? unicast, CancellationToken ct) =>
        SendAnnouncementAsync(CreateAnnouncement(type), unicast, ct);

    /// <summary>
    /// Re-check a peer whose hub connection closed cleanly: a unicast hello makes them answer
    /// hello_ack (which re-registers them) or stay silent, after which the heartbeat expiry removes
    /// them on the normal schedule instead of the hint removing a possibly-alive peer outright.
    /// </summary>
    public Task ReCheckAsync(PeerInfo peer, CancellationToken ct = default)
    {
        _logger.LogInformation("Discovery: re-checking {NodeId} ({Name}) after its hub connection closed",
            peer.NodeId, peer.UserName);
        IEnumerable<IPEndPoint>? unicast = ReCheckTarget(peer, _options) is { } target ? [target] : null;
        return SendAnnouncementAsync(CreateAnnouncement("hello"), unicast, ct);
    }

    /// <summary>
    /// Where a re-check hello goes: the address the peer last announced, on the discovery port. The
    /// hub port only speaks TCP, so a hello sent there would never be heard.
    /// </summary>
    internal static IPEndPoint? ReCheckTarget(PeerInfo peer, MessengerOptions options) =>
        !string.IsNullOrEmpty(peer.PrimaryAddress) && IPAddress.TryParse(peer.PrimaryAddress, out var ip)
            ? new IPEndPoint(ip, options.DiscoveryPort)
            : null;

    private DiscoveryAnnouncement CreateAnnouncement(string type)
    {
        var timestamp = _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds();
        var status = PresenceStatusNames.ToWire(SelfStatus);
        return new()
        {
            Type = type,
            NodeId = _identity.NodeId,
            UserName = _options.UserName,
            HostName = PlatformInfo.HostName,
            GroupName = _options.GroupName,
            Os = PlatformInfo.OsName,
            HubPort = _options.HubPort,
            AppVersion = _options.AppVersion,
            Addresses = _localAddresses,
            TimestampUnix = timestamp,
            Status = status,
            StatusSignature = PresenceSigner.Sign(_auth.LanKey, _identity.NodeId, timestamp, status) ?? ""
        };
    }

    private async Task SendAnnouncementAsync(DiscoveryAnnouncement announcement,
        IEnumerable<IPEndPoint>? unicast, CancellationToken ct)
    {
        var socket = _socket;
        if (socket is null)
            return;

        var bytes = DiscoveryPacketCodec.Encode(announcement, _auth);
        var targets = new List<IPEndPoint>();
        if (unicast is not null)
            targets.AddRange(unicast);
        else if (announcement.Type != "hello_ack")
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
                _logger.LogInformation("Discovery: BYE received from {NodeId} ({Name}); removing the peer now",
                    packet.NodeId, packet.UserName);
                _peers.Remove(packet.NodeId); // idempotent: repeated BYEs find nothing and do nothing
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
                ClockSkewSeconds = packet.TimestampUnix - _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds(),
                Status = PresenceStatusNames.FromWire(packet.Status)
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

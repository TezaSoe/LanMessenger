using System.Collections.Concurrent;
using LanMessenger.Core.Models;

namespace LanMessenger.Core.Peers;

public sealed record PeerChange(PeerInfo Peer, bool Removed, bool IsNew = false);

/// <summary>Thread-safe registry of peers seen on the LAN.</summary>
public sealed class PeerRegistry
{
    private readonly ConcurrentDictionary<string, PeerInfo> _peers = new(StringComparer.Ordinal);

    public event EventHandler<PeerChange>? Changed;

    public PeerInfo? Self { get; set; }

    public IReadOnlyList<PeerInfo> Snapshot =>
        _peers.Values.OrderBy(p => p.UserName, StringComparer.OrdinalIgnoreCase).ToList();

    public PeerInfo? Find(string nodeId) =>
        _peers.TryGetValue(nodeId, out var peer) ? peer : null;

    public bool Upsert(PeerInfo peer)
    {
        if (Self is not null && peer.NodeId == Self.NodeId)
            return false;

        var isNew = false;
        _peers.AddOrUpdate(peer.NodeId,
            _ => { isNew = true; return peer; },
            (_, existing) =>
            {
                if (peer.LastSeenUtc < existing.LastSeenUtc)
                    return existing;
                return peer;
            });

        Changed?.Invoke(this, new PeerChange(peer, false, isNew));
        return isNew;
    }

    public bool Remove(string nodeId, out PeerInfo? peer)
    {
        var removed = _peers.TryRemove(nodeId, out peer);
        if (removed && peer is not null)
            Changed?.Invoke(this, new PeerChange(peer, true));
        return removed;
    }

    public PeerInfo? Remove(string nodeId) =>
        Remove(nodeId, out var peer) ? peer : null;

    public void Touch(string nodeId, DateTimeOffset seenUtc)
    {
        if (_peers.TryGetValue(nodeId, out var existing) && seenUtc > existing.LastSeenUtc)
            _peers[nodeId] = existing with { LastSeenUtc = seenUtc };
    }

    public IReadOnlyList<PeerInfo> Expire(DateTimeOffset olderThanUtc)
    {
        var expired = _peers.Values.Where(p => p.LastSeenUtc < olderThanUtc).ToList();
        foreach (var peer in expired)
            Remove(peer.NodeId);
        return expired;
    }
}

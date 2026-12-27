using System.Text.Json;
using LanMessenger.Core.Models;

namespace LanMessenger.Core.Storage;

/// <summary>A peer that has saved messages or transfers, with the newest name they were saved under.</summary>
public sealed record HistoryPeer(string NodeId, string Name, DateTimeOffset LastUtc);

/// <summary>What this computer remembers about a peer, so it can be listed while it is offline.</summary>
public sealed record KnownPeer
{
    public string NodeId { get; init; } = "";
    public string Name { get; init; } = "";
    public string HostName { get; init; } = "";
    public string Os { get; init; } = "";
    public DateTimeOffset LastSeenUtc { get; init; }

    /// <summary>The name before the last change, and when this computer first saw the new one.</summary>
    public string? PreviousName { get; init; }
    public DateTimeOffset? NameChangedUtc { get; init; }

    /// <summary>The user removed the peer from the list; its messages stay in the database.</summary>
    public bool Hidden { get; init; }
}

/// <summary>Local, never-transmitted memory of the peers seen on the LAN.</summary>
public interface IKnownPeerStore
{
    /// <summary>How long the conversation header still names the previous name.</summary>
    static readonly TimeSpan FormerNamePeriod = TimeSpan.FromDays(7);

    KnownPeer? Find(string nodeId);

    /// <summary>The previous name while the change is recent, otherwise null.</summary>
    string? FormerName(string nodeId);

    Task LoadAsync(CancellationToken ct = default);

    /// <summary>Adds peers that are only known from saved messages; an entry that exists is kept as it is.</summary>
    Task AddFromHistoryAsync(IEnumerable<HistoryPeer> peers, CancellationToken ct = default);

    /// <summary>
    /// Records an announcement. It arrives with every heartbeat, so the file is written only when the
    /// name, host or OS changed, when the saved time is old, or when <paramref name="saveNow"/> is set.
    /// </summary>
    Task SeenAsync(PeerInfo peer, bool saveNow = false, CancellationToken ct = default);

    Task SetHiddenAsync(string nodeId, bool hidden, CancellationToken ct = default);
}

/// <summary>
/// known-peers.json beside nicknames.json. The entries can be rebuilt from the database, so a corrupt
/// file starts empty instead of stopping the app.
/// </summary>
public sealed class JsonKnownPeerStore : IKnownPeerStore
{
    /// <summary>A crash loses at most this much of a peer's "last seen" time.</summary>
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _fileGate = new(1, 1);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, KnownPeer> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _savedSeen = new(StringComparer.Ordinal);

    public JsonKnownPeerStore(string dataDirectory, TimeProvider? clock = null)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "known-peers.json");
        _clock = clock ?? TimeProvider.System;
    }

    public string FilePath => _path;

    public KnownPeer? Find(string nodeId)
    {
        lock (_gate)
            return _peers.GetValueOrDefault(nodeId);
    }

    public string? FormerName(string nodeId) =>
        Find(nodeId) is { PreviousName: { Length: > 0 } name, NameChangedUtc: { } changed } &&
        _clock.GetUtcNow() - changed < IKnownPeerStore.FormerNamePeriod
            ? name
            : null;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var stored = await ReadAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            _peers.Clear();
            _savedSeen.Clear();
            foreach (var peer in stored)
            {
                // A hand-edited file can hold null where the type says it cannot.
                if (peer is null || string.IsNullOrEmpty(peer.NodeId))
                    continue;
                _peers[peer.NodeId] = peer with
                {
                    Name = peer.Name ?? "",
                    HostName = peer.HostName ?? "",
                    Os = peer.Os ?? ""
                };
                _savedSeen[peer.NodeId] = peer.LastSeenUtc;
            }
        }
    }

    public Task AddFromHistoryAsync(IEnumerable<HistoryPeer> peers, CancellationToken ct = default)
    {
        var added = false;
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            foreach (var peer in peers)
            {
                if (string.IsNullOrEmpty(peer.NodeId) || _peers.ContainsKey(peer.NodeId))
                    continue;
                _peers[peer.NodeId] = new KnownPeer
                {
                    NodeId = peer.NodeId,
                    Name = peer.Name,
                    // The message time comes from the sender's clock, which can be ahead.
                    LastSeenUtc = peer.LastUtc < now ? peer.LastUtc : now
                };
                added = true;
            }
        }
        return added ? SaveAsync(ct) : Task.CompletedTask;
    }

    public Task SeenAsync(PeerInfo peer, bool saveNow = false, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var old = _peers.GetValueOrDefault(peer.NodeId);
            var updated = (old ?? new KnownPeer { NodeId = peer.NodeId, Name = peer.UserName }) with
            {
                HostName = peer.HostName,
                Os = peer.Os,
                LastSeenUtc = peer.LastSeenUtc
            };
            if (updated.Name != peer.UserName)
            {
                updated = updated with
                {
                    PreviousName = updated.Name,
                    NameChangedUtc = _clock.GetUtcNow(),
                    Name = peer.UserName
                };
            }
            _peers[peer.NodeId] = updated;

            var onlyTimeChanged = old is not null && old with { LastSeenUtc = updated.LastSeenUtc } == updated;
            if (onlyTimeChanged && !saveNow && _savedSeen.TryGetValue(peer.NodeId, out var saved) &&
                updated.LastSeenUtc - saved < SaveInterval)
                return Task.CompletedTask;
        }
        return SaveAsync(ct);
    }

    public Task SetHiddenAsync(string nodeId, bool hidden, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_peers.TryGetValue(nodeId, out var peer) || peer.Hidden == hidden)
                return Task.CompletedTask;
            _peers[nodeId] = peer with { Hidden = hidden };
        }
        return SaveAsync(ct);
    }

    private async Task<IReadOnlyList<KnownPeer?>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
            return [];
        try
        {
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<List<KnownPeer?>>(stream, JsonOptions, ct)
                .ConfigureAwait(false) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        await _fileGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Taken inside the file gate, so the last writer always writes the newest state.
            List<KnownPeer> snapshot;
            lock (_gate)
                snapshot = _peers.Values.OrderBy(p => p.NodeId, StringComparer.Ordinal).ToList();

            var temp = _path + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, snapshot, JsonOptions, ct).ConfigureAwait(false);
            File.Move(temp, _path, overwrite: true);

            lock (_gate)
            {
                foreach (var peer in snapshot)
                    _savedSeen[peer.NodeId] = peer.LastSeenUtc;
            }
        }
        finally
        {
            _fileGate.Release();
        }
    }
}

using Microsoft.EntityFrameworkCore;

namespace LanMessenger.Core.Storage;

/// <summary>A file transfer (sent or received) as shown in a conversation timeline.</summary>
public sealed class TransferRecord
{
    public Guid Id { get; set; }
    public string LocalNodeId { get; set; } = "";
    public string PeerNodeId { get; set; } = "";
    public string PeerName { get; set; } = "";
    public string Title { get; set; } = "";
    public string State { get; set; } = "pending";
    public string? Error { get; set; }
    public string? SavedPath { get; set; }
    public long BytesTransferred { get; set; }
    public long TotalBytes { get; set; }
    public bool IsIncoming { get; set; }
    public long TimestampUnixMs { get; set; }
}

public interface ITransferStore
{
    Task SaveAsync(TransferRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<TransferRecord>> GetForPeerAsync(string peerNodeId, int limit = 200, CancellationToken ct = default);

    /// <summary>Transfers inside [fromUnixMs, toUnixMs), oldest first.</summary>
    Task<IReadOnlyList<TransferRecord>> GetForPeerRangeAsync(string peerNodeId, long fromUnixMs, long toUnixMs,
        CancellationToken ct = default);
}

public sealed class EfTransferStore(IDbContextFactory<MessengerDbContext> factory) : ITransferStore
{
    public async Task SaveAsync(TransferRecord record, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.Transfers.FindAsync([record.Id], ct).ConfigureAwait(false);
        if (existing is null)
        {
            db.Transfers.Add(record);
        }
        else
        {
            existing.State = record.State;
            existing.Error = record.Error;
            existing.SavedPath = record.SavedPath;
            existing.BytesTransferred = record.BytesTransferred;
            existing.TotalBytes = record.TotalBytes;
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TransferRecord>> GetForPeerAsync(string peerNodeId, int limit = 200, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Transfers
            .Where(t => t.PeerNodeId == peerNodeId)
            .OrderByDescending(t => t.TimestampUnixMs)
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);
        records.Reverse();
        return records;
    }

    public async Task<IReadOnlyList<TransferRecord>> GetForPeerRangeAsync(string peerNodeId, long fromUnixMs,
        long toUnixMs, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Transfers
            .Where(t => t.PeerNodeId == peerNodeId && t.TimestampUnixMs >= fromUnixMs && t.TimestampUnixMs < toUnixMs)
            .OrderBy(t => t.TimestampUnixMs)
            .ToListAsync(ct).ConfigureAwait(false);
        return records;
    }
}

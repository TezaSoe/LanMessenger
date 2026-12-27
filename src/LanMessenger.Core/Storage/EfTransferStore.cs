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

    // Offer persistence: these make the offer restorable after a restart. Everything is nullable or
    // defaulted, so a v1.0.0 build still opens the database after a downgrade.
    public long? OfferExpiresUnixMs { get; set; }
    public long? OfferLifetimeSeconds { get; set; }
    public string? ReceiveFolder { get; set; }
    public List<TransferFileRecord> Files { get; set; } = [];
}

/// <summary>One file of a saved offer; deleted together with its transfer row.</summary>
public sealed class TransferFileRecord
{
    public Guid Id { get; set; }
    public Guid TransferId { get; set; }
    public string FileId { get; set; } = "";
    public int Position { get; set; }
    public string RelativePath { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string? AccessToken { get; set; }
    public string? LocalPath { get; set; }
    public long? LastWriteUnixMs { get; set; }
    public bool IsCompleted { get; set; }
}

public interface ITransferStore
{
    Task SaveAsync(TransferRecord record, CancellationToken ct = default);

    /// <summary>One saved card by id, or null when it was never written.</summary>
    Task<TransferRecord?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Whether a card with this id was ever written. Synchronous on purpose: an offer arrives on the
    /// hub's ordered dispatch loop, and the check must happen in that order or a cancel that follows
    /// the offer could overtake it while the database is being asked.
    /// </summary>
    bool Contains(Guid id);
    Task<IReadOnlyList<TransferRecord>> GetForPeerAsync(string peerNodeId, int limit = 200, CancellationToken ct = default);

    /// <summary>Transfers inside [fromUnixMs, toUnixMs), oldest first.</summary>
    Task<IReadOnlyList<TransferRecord>> GetForPeerRangeAsync(string peerNodeId, long fromUnixMs, long toUnixMs,
        CancellationToken ct = default);

    /// <summary>Every distinct saved file path, so startup cleanup knows which downloaded or pasted files a card still points at.</summary>
    Task<IReadOnlyList<string>> GetSavedPathsAsync(CancellationToken ct = default);

    /// <summary>Records a received file as finished at <paramref name="localPath"/>; a resume or restart reads it back.</summary>
    Task UpdateFileAsync(Guid transferId, string fileId, string? localPath = null, bool? isCompleted = null,
        CancellationToken ct = default);

    /// <summary>Records where the files of a download (by file id) are going to be written, before it starts.</summary>
    Task SaveFileTargetsAsync(Guid transferId, IReadOnlyDictionary<string, string> targets, CancellationToken ct = default);

    /// <summary>Removes the download tokens of a transfer whose files can no longer be downloaded.</summary>
    Task ClearAccessTokensAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>
    /// Every saved row whose offer can still be answered, served, cancelled or resumed, oldest first —
    /// the rows a restart puts back into memory. Rows in closed states and rows without offer details
    /// are not included.
    /// </summary>
    Task<IReadOnlyList<TransferRecord>> GetOpenOffersAsync(CancellationToken ct = default);

    /// <summary>Every peer with at least one saved transfer.</summary>
    Task<IReadOnlyList<HistoryPeer>> GetPeersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<HistoryPeer>>([]);
}

public sealed class EfTransferStore(IDbContextFactory<MessengerDbContext> factory) : ITransferStore
{
    public async Task SaveAsync(TransferRecord record, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // An offer and its files go in together: a row without its file rows can never be restored.
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var existing = await db.Transfers.FindAsync([record.Id], ct).ConfigureAwait(false);
        if (existing is null)
        {
            db.Transfers.Add(record);
        }
        else
        {
            existing.State = record.State;
            existing.Error = record.Error;
            // A status update carries no path; it must not erase the one saved with the offer, or the
            // sender's preview and a received file's "Show in folder" would go away after a restart.
            if (record.SavedPath is not null)
                existing.SavedPath = record.SavedPath;
            existing.BytesTransferred = record.BytesTransferred;
            existing.TotalBytes = record.TotalBytes;
            // Offer details are written once, with the offer; progress snapshots carry none of them.
            if (record.OfferExpiresUnixMs is not null)
                existing.OfferExpiresUnixMs = record.OfferExpiresUnixMs;
            if (record.OfferLifetimeSeconds is not null)
                existing.OfferLifetimeSeconds = record.OfferLifetimeSeconds;
            if (record.ReceiveFolder is not null)
                existing.ReceiveFolder = record.ReceiveFolder;
            if (record.Files.Count > 0)
            {
                // The file rows of an offer never change (except local path / completion flag), so the
                // offer's own write replaces them wholesale and later snapshots leave them alone.
                var old = await db.Files.Where(f => f.TransferId == record.Id).ToListAsync(ct).ConfigureAwait(false);
                db.Files.RemoveRange(old);
                foreach (var file in record.Files)
                {
                    file.TransferId = record.Id;
                    db.Files.Add(file);
                }
            }
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<TransferRecord?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Transfers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
    }

    public bool Contains(Guid id)
    {
        using var db = factory.CreateDbContext();
        return db.Transfers.Any(t => t.Id == id);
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

    public async Task<IReadOnlyList<string>> GetSavedPathsAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var cardPaths = await db.Transfers
            .Where(t => t.SavedPath != null)
            .Select(t => t.SavedPath!)
            .ToListAsync(ct).ConfigureAwait(false);
        // Each file of an offer also points at its own copy (the source on the sender, the finished
        // file on the receiver), so a pasted PNG inside a multi-file transfer survives cleanup too.
        var filePaths = await db.Files
            .Where(f => f.LocalPath != null)
            .Select(f => f.LocalPath!)
            .ToListAsync(ct).ConfigureAwait(false);
        return cardPaths.Concat(filePaths).Distinct().ToList();
    }

    public async Task<IReadOnlyList<TransferRecord>> GetOpenOffersAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // What a restart can still act on: the sender's offers (offered, or answered but not finished,
        // plus failed / cancelled by the receiver because the receiver may resume, and cancelled
        // because the peer may not have heard of the cancel yet), and the receiver's
        // offers that were never answered or that can be resumed after the interruption.
        var restorableSender = new[] { "offered", "accepted", "downloading", "failed", "cancelledByReceiver", "undelivered", "cancelled" };
        var restorableReceiver = new[] { "offered", "accepted", "downloading", "failed", "cancelled" };
        var outgoing = await db.Transfers.Include(t => t.Files)
            .Where(t => !t.IsIncoming && restorableSender.Contains(t.State))
            .ToListAsync(ct).ConfigureAwait(false);
        var incoming = await db.Transfers.Include(t => t.Files)
            .Where(t => t.IsIncoming && restorableReceiver.Contains(t.State))
            .ToListAsync(ct).ConfigureAwait(false);
        return outgoing.Concat(incoming).OrderBy(t => t.TimestampUnixMs).ToList();
    }

    public async Task<IReadOnlyList<HistoryPeer>> GetPeersAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var newest = await db.Transfers
            .GroupBy(t => t.PeerNodeId)
            .Select(g => new { NodeId = g.Key, Last = g.Max(t => t.TimestampUnixMs) })
            .ToListAsync(ct).ConfigureAwait(false);
        var peers = new List<HistoryPeer>();
        foreach (var peer in newest)
        {
            var name = await db.Transfers
                .Where(t => t.PeerNodeId == peer.NodeId && t.PeerName != "")
                .OrderByDescending(t => t.TimestampUnixMs)
                .Select(t => t.PeerName)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            peers.Add(new HistoryPeer(peer.NodeId, name ?? "", DateTimeOffset.FromUnixTimeMilliseconds(peer.Last)));
        }
        return peers;
    }

    public async Task UpdateFileAsync(Guid transferId, string fileId, string? localPath = null, bool? isCompleted = null,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var file = await db.Files.FirstOrDefaultAsync(f => f.TransferId == transferId && f.FileId == fileId, ct)
            .ConfigureAwait(false);
        if (file is null)
            return;
        if (localPath is not null)
            file.LocalPath = localPath;
        if (isCompleted is not null)
            file.IsCompleted = isCompleted.Value;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task SaveFileTargetsAsync(Guid transferId, IReadOnlyDictionary<string, string> targets,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var files = await db.Files.Where(f => f.TransferId == transferId).ToListAsync(ct).ConfigureAwait(false);
        foreach (var file in files)
        {
            if (!targets.TryGetValue(file.FileId, out var target))
                continue;
            file.LocalPath = target;
            file.IsCompleted = false;
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task ClearAccessTokensAsync(Guid transferId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var open = await db.Files
            .Where(f => f.TransferId == transferId && f.AccessToken != null)
            .ToListAsync(ct).ConfigureAwait(false);
        if (open.Count == 0)
            return;
        foreach (var file in open)
            file.AccessToken = null;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}

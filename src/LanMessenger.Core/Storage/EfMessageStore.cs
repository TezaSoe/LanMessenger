using Microsoft.EntityFrameworkCore;
using LanMessenger.Core.Models;

namespace LanMessenger.Core.Storage;

public sealed class MessageRecord
{
    public Guid Id { get; set; }
    public string LocalNodeId { get; set; } = "";
    public string PeerNodeId { get; set; } = "";
    public string PeerName { get; set; } = "";
    public string Text { get; set; } = "";
    public long TimestampUnixMs { get; set; }
    public MessageState State { get; set; }
    public bool IsIncoming { get; set; }
}

public sealed class MessengerDbContext(DbContextOptions<MessengerDbContext> options) : DbContext(options)
{
    public DbSet<MessageRecord> Messages => Set<MessageRecord>();
    public DbSet<TransferRecord> Transfers => Set<TransferRecord>();
    public DbSet<TransferFileRecord> Files => Set<TransferFileRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MessageRecord>(entity =>
        {
            entity.ToTable("Messages");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.LocalNodeId).HasMaxLength(64).IsRequired();
            entity.Property(m => m.PeerNodeId).HasMaxLength(64).IsRequired();
            entity.Property(m => m.PeerName).HasMaxLength(256);
            entity.Property(m => m.Text).IsRequired();
            entity.Property(m => m.State).HasConversion<int>();
            entity.HasIndex(m => new { m.LocalNodeId, m.PeerNodeId, m.TimestampUnixMs });
            entity.HasIndex(m => new { m.PeerNodeId, m.TimestampUnixMs });
            entity.HasIndex(m => m.State);
        });

        modelBuilder.Entity<TransferRecord>(entity =>
        {
            entity.ToTable("Transfers");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.LocalNodeId).HasMaxLength(64).IsRequired();
            entity.Property(t => t.PeerNodeId).HasMaxLength(64).IsRequired();
            entity.Property(t => t.PeerName).HasMaxLength(256);
            entity.Property(t => t.Title).IsRequired();
            entity.Property(t => t.State).HasMaxLength(32);
            entity.HasMany(t => t.Files).WithOne().HasForeignKey(f => f.TransferId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(t => new { t.PeerNodeId, t.TimestampUnixMs });
        });

        modelBuilder.Entity<TransferFileRecord>(entity =>
        {
            entity.ToTable("TransferFiles");
            entity.HasKey(f => f.Id);
            entity.Property(f => f.FileId).HasMaxLength(64).IsRequired();
            entity.Property(f => f.RelativePath).IsRequired();
            entity.Property(f => f.Sha256).HasMaxLength(128).IsRequired();
            entity.Property(f => f.AccessToken).HasMaxLength(128);
            entity.Property(f => f.LocalPath);
        });
    }
}

public sealed class MessengerDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<MessengerDbContext>
{
    public MessengerDbContext CreateDbContext(string[] args)
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LanMessenger", "design.db");
        var options = new DbContextOptionsBuilder<MessengerDbContext>()
            .UseSqlite($"Data Source={path}")
            .Options;
        return new MessengerDbContext(options);
    }
}

public sealed class EfMessageStore(IDbContextFactory<MessengerDbContext> factory) : IMessageStore
{
    public async Task<bool> SaveMessageAsync(ChatMessage message, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.Messages.FindAsync([message.Id], ct).ConfigureAwait(false);
        var isNew = existing is null;
        if (existing is null)
        {
            db.Messages.Add(ToRecord(message));
        }
        else
        {
            var updated = ToRecord(message);
            existing.LocalNodeId = updated.LocalNodeId;
            existing.PeerNodeId = updated.PeerNodeId;
            existing.PeerName = updated.PeerName;
            existing.Text = updated.Text;
            existing.TimestampUnixMs = updated.TimestampUnixMs;
            existing.State = updated.State;
            existing.IsIncoming = updated.IsIncoming;
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return isNew;
    }

    public async Task UpdateMessageStateAsync(Guid messageId, MessageState state, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var record = await db.Messages.FindAsync([messageId], ct).ConfigureAwait(false);
        if (record is null)
            return;
        record.State = state;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<ChatMessage?> GetMessageAsync(Guid messageId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var record = await db.Messages.FindAsync([messageId], ct).ConfigureAwait(false);
        return record is null ? null : ToModel(record);
    }

    public async Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, int limit = 500, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Messages
            .Where(m => m.PeerNodeId == peerNodeId)
            .OrderByDescending(m => m.TimestampUnixMs)
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);
        records.Reverse();
        return records.Select(ToModel).ToList();
    }

    public async Task<IReadOnlyList<ChatMessage>> GetConversationPageAsync(string peerNodeId, long beforeUnixMs, int limit,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Messages
            .Where(m => m.PeerNodeId == peerNodeId && m.TimestampUnixMs < beforeUnixMs)
            .OrderByDescending(m => m.TimestampUnixMs)
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);
        records.Reverse();
        return records.Select(ToModel).ToList();
    }

    public async Task<IReadOnlyList<ChatMessage>> SearchAsync(string query, string? peerNodeId, int limit,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = db.Messages.Where(m => EF.Functions.Like(m.Text, $"%{query}%"));
        if (!string.IsNullOrEmpty(peerNodeId))
            rows = rows.Where(m => m.PeerNodeId == peerNodeId);
        var records = await rows
            .OrderByDescending(m => m.TimestampUnixMs)
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);
        records.Reverse();
        return records.Select(ToModel).ToList();
    }

    public async Task<IReadOnlyList<ChatMessage>> GetConversationRangeAsync(string peerNodeId, long fromUnixMs, long toUnixMs,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Messages
            .Where(m => m.PeerNodeId == peerNodeId && m.TimestampUnixMs >= fromUnixMs && m.TimestampUnixMs <= toUnixMs)
            .OrderBy(m => m.TimestampUnixMs)
            .ToListAsync(ct).ConfigureAwait(false);
        return records.Select(ToModel).ToList();
    }

    public async Task<IReadOnlyList<ChatMessage>> GetRecentAsync(int limit = 200, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Messages
            .OrderByDescending(m => m.TimestampUnixMs)
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);
        records.Reverse();
        return records.Select(ToModel).ToList();
    }

    public async Task<IReadOnlyList<ChatMessage>> GetPendingAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.Messages
            .Where(m => !m.IsIncoming && (m.State == MessageState.Pending || m.State == MessageState.Failed))
            .OrderBy(m => m.TimestampUnixMs)
            .ToListAsync(ct).ConfigureAwait(false);
        return records.Select(ToModel).ToList();
    }

    public async Task DeleteMessageAsync(Guid messageId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var record = await db.Messages.FindAsync([messageId], ct).ConfigureAwait(false);
        if (record is null)
            return;
        db.Messages.Remove(record);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HistoryPeer>> GetPeersAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var newest = await db.Messages
            .GroupBy(m => m.PeerNodeId)
            .Select(g => new { NodeId = g.Key, Last = g.Max(m => m.TimestampUnixMs) })
            .ToListAsync(ct).ConfigureAwait(false);
        var peers = new List<HistoryPeer>();
        foreach (var peer in newest)
        {
            var name = await db.Messages
                .Where(m => m.PeerNodeId == peer.NodeId && m.PeerName != "")
                .OrderByDescending(m => m.TimestampUnixMs)
                .Select(m => m.PeerName)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            peers.Add(new HistoryPeer(peer.NodeId, name ?? "", DateTimeOffset.FromUnixTimeMilliseconds(peer.Last)));
        }
        return peers;
    }

    private static MessageRecord ToRecord(ChatMessage message) => new()
    {
        Id = message.Id,
        LocalNodeId = message.LocalNodeId,
        PeerNodeId = message.PeerNodeId,
        PeerName = message.PeerName,
        Text = message.Text,
        TimestampUnixMs = message.TimestampUtc.ToUnixTimeMilliseconds(),
        State = message.State,
        IsIncoming = message.IsIncoming
    };

    private static ChatMessage ToModel(MessageRecord record) => new()
    {
        Id = record.Id,
        LocalNodeId = record.LocalNodeId,
        PeerNodeId = record.PeerNodeId,
        PeerName = record.PeerName,
        Text = record.Text,
        TimestampUtc = DateTimeOffset.FromUnixTimeMilliseconds(record.TimestampUnixMs),
        State = record.State,
        IsIncoming = record.IsIncoming
    };
}

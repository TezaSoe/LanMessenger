using LanMessenger.Core.Models;

namespace LanMessenger.Core.Hubs;

public sealed record FileEntryDto(
    string FileId,
    string RelativePath,
    long SizeBytes,
    string Sha256,
    string AccessToken);

public sealed record FileOfferDto
{
    public required Guid TransferId { get; init; }
    public required string FromNodeId { get; init; }
    public required string FromName { get; init; }
    public required string Title { get; init; }
    public required IReadOnlyList<FileEntryDto> Files { get; init; }
    public long TotalBytes { get; init; }
    public DateTimeOffset ExpiresUtc { get; init; }

    /// <summary>
    /// How long an unanswered offer stays open in seconds: 0 = no limit, missing = an older peer
    /// whose ExpiresUtc is used as before.
    /// </summary>
    public long? LifetimeSeconds { get; init; }

    /// <summary>
    /// When the sender composed the offer, to the millisecond. It orders the card against the
    /// sender's text; missing from an older peer, the receiver then uses the receive time.
    /// </summary>
    public DateTimeOffset? CreatedUtc { get; init; }
}

public sealed record FileOfferReceived(FileOfferDto Offer);

public sealed record FileOfferResponse(Guid TransferId, string FromNodeId, bool Accepted);

public sealed record TransferProgress
{
    public required Guid TransferId { get; init; }
    public required string PeerName { get; init; }
    public required string FileName { get; init; }
    public long BytesTransferred { get; init; }
    public long TotalBytes { get; init; }
    public required string State { get; init; }
    public string? Error { get; init; }

    /// <summary>The other party of the transfer: the sender for a received one, the recipient for a sent one.</summary>
    public string PeerNodeId { get; init; } = "";

    public bool IsIncoming { get; init; }

    /// <summary>The saved file for a received transfer; for a sent one, the local source, so the sender can
    /// preview it at once. A folder transfer points at the folder on both sides.
    /// </summary>
    public string? LocalPath { get; init; }

    /// <summary>The offer's creation time, so a live card sits where it will after a reload.</summary>
    public DateTimeOffset? CreatedUtc { get; init; }
}

/// <summary>A receiver telling the sender what became of the transfer it offered.</summary>
public sealed record TransferStatus
{
    public required Guid TransferId { get; init; }
    public required string FromNodeId { get; init; }
    public required string State { get; init; }
    public required string FileName { get; init; }
    public long BytesTransferred { get; init; }
    public long TotalBytes { get; init; }
    public string? Error { get; init; }
}

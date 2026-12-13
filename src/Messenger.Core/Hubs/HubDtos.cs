using Messenger.Core.Models;

namespace Messenger.Core.Hubs;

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

    /// <summary>Where a received transfer was saved; only the receiving side knows it.</summary>
    public string? LocalPath { get; init; }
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

namespace LanMessenger.Core.Models;

public enum MessageState
{
    Pending = 0,
    Sent = 1,
    Delivered = 2,
    Read = 3,
    Failed = 4
}

public sealed record ChatMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string LocalNodeId { get; init; }
    public required string PeerNodeId { get; init; }
    public required string PeerName { get; init; }
    public required string Text { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public MessageState State { get; init; } = MessageState.Pending;
    public bool IsIncoming { get; init; }
}

public sealed record MessageEnvelope
{
    public required Guid Id { get; init; }
    public required string FromNodeId { get; init; }
    public required string FromName { get; init; }
    public required IReadOnlyList<string> ToNodeIds { get; init; }
    public required string Text { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record MessageStateChanged
{
    public required Guid MessageId { get; init; }
    public required string PeerNodeId { get; init; }
    public required MessageState State { get; init; }

    /// <summary>Why the message failed, in words for the user (for example a clock-skew rejection).</summary>
    public string? Reason { get; init; }
}

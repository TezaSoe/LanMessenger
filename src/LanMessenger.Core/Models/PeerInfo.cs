namespace LanMessenger.Core.Models;

public enum PeerSource
{
    Discovery = 0,
    Manual = 1
}

public sealed record PeerInfo
{
    public required string NodeId { get; init; }
    public required string UserName { get; init; }
    public required string HostName { get; init; }
    public string GroupName { get; init; } = "";
    public string Os { get; init; } = "";
    public int HubPort { get; init; }
    public string AppVersion { get; init; } = "";
    public IReadOnlyList<string> Addresses { get; init; } = [];
    public DateTimeOffset LastSeenUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Reported presence; a missing or unknown status counts as Active.</summary>
    public Presence.PresenceStatus Status { get; init; } = Presence.PresenceStatus.Active;

    public string PrimaryAddress => Addresses.Count > 0 ? Addresses[0] : "";
}

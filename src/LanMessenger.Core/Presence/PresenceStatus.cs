namespace LanMessenger.Core.Presence;

/// <summary>
/// The presence a peer reports. A missing or unknown value counts as Active, which is what the
/// default automatic mode produces on a node that has nothing to say.
/// </summary>
public enum PresenceStatus
{
    Active = 0,
    Busy = 1,
    Idle = 2
}

public static class PresenceStatusNames
{
    public const string Active = "Active";
    public const string Busy = "Busy";
    public const string Idle = "Idle";

    /// <summary>The wire name, or null when the value is missing or unknown (both mean Active).</summary>
    public static string? ToWire(PresenceStatus status) => status switch
    {
        PresenceStatus.Active => null,
        PresenceStatus.Busy => Busy,
        PresenceStatus.Idle => Idle,
        _ => null
    };

    /// <summary>Parses a wire name; a missing or unknown name is Active.</summary>
    public static PresenceStatus FromWire(string? name) => name switch
    {
        Busy => PresenceStatus.Busy,
        Idle => PresenceStatus.Idle,
        _ => PresenceStatus.Active
    };
}

/// <summary>How the user picked their status. Automatic derives it from computer input.</summary>
public enum PresenceMode
{
    Automatic = 0,
    Active = 1,
    Busy = 2,
    Idle = 3
}

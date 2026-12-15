namespace LanMessenger.Core;

/// <summary>
/// Ports used when settings do not say otherwise. 2425 is commonly taken by other LAN software,
/// so both defaults moved; the old numbers stay here for migrating files written by v1.0.0.
/// </summary>
public static class DefaultPorts
{
    /// <summary>UDP port for discovery announce, reply, heartbeat and BYE.</summary>
    public const int Discovery = 24700;

    /// <summary>TCP port for the SignalR hub.</summary>
    public const int Hub = 24701;

    /// <summary>Discovery port saved by v1.0.0; a stored value equal to it is migrated on load.</summary>
    public const int LegacyDiscovery = 2425;

    /// <summary>Hub port saved by v1.0.0; a stored value equal to it is migrated on load.</summary>
    public const int LegacyHub = 2426;
}

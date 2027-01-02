using System.Runtime.Versioning;

namespace LanMessenger.Core.Presence;

/// <summary>
/// Seconds since the last keyboard or mouse input on the whole computer, for the automatic Idle
/// status. Returns null where it is not available (Linux without GNOME, or when the OS call fails); callers then
/// stay Active. It never needs a permission: GetLastInputInfo on Windows and
/// CGEventSourceSecondsSinceLastEventType on macOS read input timing only.
/// </summary>
public interface IIdleTimeSource
{
    /// <summary>Seconds since the last input, or null when not available.</summary>
    double? GetSecondsSinceLastInput();
}

public sealed class NoIdleTimeSource : IIdleTimeSource
{
    public double? GetSecondsSinceLastInput() => null;
}

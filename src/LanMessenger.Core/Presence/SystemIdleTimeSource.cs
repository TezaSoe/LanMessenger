using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LanMessenger.Core.Presence;

/// <summary>
/// Idle time from the operating system: GetLastInputInfo on Windows,
/// CGEventSourceSecondsSinceLastEventType on macOS, and the GNOME desktop on Linux. Other Linux desktops
/// stay Active.
/// </summary>
public sealed partial class SystemIdleTimeSource : IIdleTimeSource
{
    private readonly GnomeIdleTime _gnome = new(TimeProvider.System);

    public double? GetSecondsSinceLastInput()
    {
        if (OperatingSystem.IsWindows())
            return GetWindowsSecondsSinceLastInput();
        if (OperatingSystem.IsMacOS())
            return GetMacSecondsSinceLastInput();
        if (OperatingSystem.IsLinux())
            return _gnome.GetSeconds();
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static double? GetWindowsSecondsSinceLastInput()
    {
        var input = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref input))
            return null;
        return WindowsIdleSeconds((uint)Environment.TickCount, input.dwTime);
    }

    /// <summary>
    /// Both values are the 32-bit millisecond counter that starts again after 49.7 days. Subtracting
    /// without overflow checks gives the right distance across that point, too.
    /// </summary>
    internal static double WindowsIdleSeconds(uint now, uint lastInput) =>
        Math.Max(0, unchecked((int)(now - lastInput))) / 1000.0;

    [SupportedOSPlatform("macos")]
    private static double? GetMacSecondsSinceLastInput()
    {
        // Any input, so typing without touching the mouse counts as well.
        var seconds = CGEventSourceSecondsSinceLastEventType(HidSystemState, AnyInputEventType);
        return seconds < 0 ? null : seconds;
    }

#pragma warning disable CA2101 // strings not involved
    [DllImport("user32.dll", SetLastError = false)]
    [SupportedOSPlatform("windows")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    /// <summary>kCGEventSourceStateHIDSystemState: what the hardware reports.</summary>
    private const int HidSystemState = 1;
    /// <summary>kCGAnyInputEventType.</summary>
    private const uint AnyInputEventType = uint.MaxValue;

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [SupportedOSPlatform("macos")]
    private static extern double CGEventSourceSecondsSinceLastEventType(int stateId, uint eventType);
#pragma warning restore CA2101
}

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LanMessenger.Core.Presence;

/// <summary>
/// Idle time from the operating system: GetLastInputInfo on Windows,
/// CGEventSourceSecondsSinceLastEventType on macOS, and not available elsewhere (Linux stays Active).
/// </summary>
public sealed partial class SystemIdleTimeSource : IIdleTimeSource
{
    public double? GetSecondsSinceLastInput()
    {
        if (OperatingSystem.IsWindows())
            return GetWindowsSecondsSinceLastInput();
        if (OperatingSystem.IsMacOS())
            return GetMacSecondsSinceLastInput();
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static double? GetWindowsSecondsSinceLastInput()
    {
        var input = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref input))
            return null;
        var uptime = (uint)Environment.TickCount;
        if (input.dwTime > uptime)
            return 0;
        return (uptime - input.dwTime) / 1000.0;
    }

    [SupportedOSPlatform("macos")]
    private static double? GetMacSecondsSinceLastInput()
    {
        var any = (ulong)CGEventType.kCGEventMouseMoved; // any event type; the call scans all sources
        var seconds = CGEventSourceSecondsSinceLastEventType(CGEventSourceStateID.CombinedSessionState, any);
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

    private enum CGEventSourceStateID
    {
        HIDSystemState = 0,
        CombinedSessionState = 1
    }

    private enum CGEventType
    {
        kCGEventMouseMoved = 5
    }

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [SupportedOSPlatform("macos")]
    private static extern double CGEventSourceSecondsSinceLastEventType(CGEventSourceStateID stateID, ulong eventType);
#pragma warning restore CA2101
}

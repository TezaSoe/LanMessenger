using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LanMessenger.Core.Session;

/// <summary>
/// Reads the session state from the operating system: the Remote Desktop Services session list on
/// Windows, the console user on macOS, and systemd-logind on Linux. None of them needs a permission.
/// Anything that fails or is missing gives <see cref="SessionFront.Unknown"/>.
/// </summary>
public sealed class SystemSessionSource : ISessionSource
{
    public SessionFront Read()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return ReadWindows();
            if (OperatingSystem.IsMacOS())
                return ReadMac();
            if (OperatingSystem.IsLinux())
                return ReadLinux();
        }
        catch (Exception)
        {
            // A missing library or function (Linux without systemd): not known.
        }
        return SessionFront.Unknown;
    }

    // ---- Windows -----------------------------------------------------------------------------

    internal const int WtsActive = 0;
    internal const int WtsDisconnected = 4;

    /// <summary>
    /// "Switch user" disconnects the session; a locked one (Win+L) stays active. Closing a Remote
    /// Desktop window disconnects it too, so another active session is required as well.
    /// </summary>
    internal static SessionFront FromWindowsSessions(int ownId, IReadOnlyList<(int Id, int State)> sessions)
    {
        var own = sessions.Where(s => s.Id == ownId).Select(s => (int?)s.State).FirstOrDefault();
        if (own is null)
            return SessionFront.Unknown;
        if (own == WtsActive)
            return SessionFront.Own;
        return own == WtsDisconnected && sessions.Any(s => s.Id != ownId && s.State == WtsActive)
            ? SessionFront.OtherUser
            : SessionFront.Nobody;
    }

    [SupportedOSPlatform("windows")]
    private static SessionFront ReadWindows()
    {
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out var ownId) ||
            !WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var buffer, out var count))
            return SessionFront.Unknown;
        try
        {
            var size = Marshal.SizeOf<WTS_SESSION_INFO>();
            var sessions = new List<(int, int)>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(buffer + i * size);
                sessions.Add((info.SessionId, info.State));
            }
            return FromWindowsSessions((int)ownId, sessions);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public int SessionId;
        public IntPtr WinStationName;
        public int State;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, uint reserved, uint version,
        out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    // ---- macOS -------------------------------------------------------------------------------

    /// <summary>Ids below this belong to the system, such as the setup assistant.</summary>
    private const uint FirstMacUserId = 500;

    /// <summary>The login window has no user, or reports the name "loginwindow".</summary>
    internal static SessionFront FromMacConsole(string? consoleUser, uint consoleId, uint ownId)
    {
        if (string.IsNullOrEmpty(consoleUser) || consoleUser == "loginwindow")
            return SessionFront.Nobody;
        if (consoleId == ownId)
            return SessionFront.Own;
        return consoleId < FirstMacUserId ? SessionFront.Nobody : SessionFront.OtherUser;
    }

    [SupportedOSPlatform("macos")]
    private static SessionFront ReadMac()
    {
        var name = SCDynamicStoreCopyConsoleUser(IntPtr.Zero, out var consoleId, out _);
        if (name == IntPtr.Zero)
            return FromMacConsole(null, 0, getuid());
        try
        {
            var text = new byte[1024];
            return CFStringGetCString(name, text, text.Length, CFStringEncodingUtf8) != 0
                ? FromMacConsole(System.Text.Encoding.UTF8.GetString(text, 0, Array.IndexOf(text, (byte)0)),
                    consoleId, getuid())
                : SessionFront.Unknown;
        }
        finally
        {
            CFRelease(name);
        }
    }

    private const uint CFStringEncodingUtf8 = 0x08000100;

    [DllImport("/System/Library/Frameworks/SystemConfiguration.framework/SystemConfiguration")]
    private static extern IntPtr SCDynamicStoreCopyConsoleUser(IntPtr store, out uint uid, out uint gid);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern byte CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr value);

    // ---- Linux -------------------------------------------------------------------------------

    /// <summary>The class is "greeter" on a sign-in screen and starts with "user" for a person.</summary>
    internal static SessionFront FromLinuxSeat(string? activeClass, uint activeId, uint ownId)
    {
        if (activeClass is null || !activeClass.StartsWith("user", StringComparison.Ordinal))
            return SessionFront.Nobody;
        return activeId == ownId ? SessionFront.Own : SessionFront.OtherUser;
    }

    [SupportedOSPlatform("linux")]
    private static SessionFront ReadLinux()
    {
        var ownId = getuid();
        // Without a seat of our own (remote session, service) a switch on the screen is not about us.
        if (OwnSeat(ownId) is not { } seat)
            return SessionFront.Unknown;
        if (sd_seat_get_active(seat, out var active, out var activeId) < 0)
            return SessionFront.Nobody;
        if (TakeString(active) is not { } session)
            return SessionFront.Nobody;
        return sd_session_get_class(session, out var activeClass) < 0
            ? SessionFront.Unknown
            : FromLinuxSeat(TakeString(activeClass), activeId, ownId);
    }

    /// <summary>
    /// The desktop may run apps outside the login session, so the process alone does not always
    /// tell which session it belongs to; the user's graphical session is the last resort.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static string? OwnSeat(uint ownId)
    {
        if (Environment.GetEnvironmentVariable("XDG_SESSION_ID") is { Length: > 0 } named && SeatOf(named) is { } seat)
            return seat;
        if (sd_pid_get_session(0, out var session) >= 0 && TakeString(session) is { } own && SeatOf(own) is { } ownSeat)
            return ownSeat;
        return sd_uid_get_display(ownId, out var display) >= 0 && TakeString(display) is { } graphical
            ? SeatOf(graphical)
            : null;
    }

    [SupportedOSPlatform("linux")]
    private static string? SeatOf(string session) =>
        sd_session_get_seat(session, out var seat) >= 0 && TakeString(seat) is { Length: > 0 } name ? name : null;

    private static string? TakeString(IntPtr text)
    {
        if (text == IntPtr.Zero)
            return null;
        try { return Marshal.PtrToStringUTF8(text); }
        finally { free(text); }
    }

    private const string Systemd = "libsystemd.so.0";

    [DllImport(Systemd)]
    private static extern int sd_pid_get_session(int pid, out IntPtr session);

    [DllImport(Systemd)]
    private static extern int sd_uid_get_display(uint uid, out IntPtr session);

    [DllImport(Systemd)]
    private static extern int sd_session_get_seat([MarshalAs(UnmanagedType.LPUTF8Str)] string session, out IntPtr seat);

    [DllImport(Systemd)]
    private static extern int sd_session_get_class([MarshalAs(UnmanagedType.LPUTF8Str)] string session, out IntPtr name);

    [DllImport(Systemd)]
    private static extern int sd_seat_get_active([MarshalAs(UnmanagedType.LPUTF8Str)] string seat,
        out IntPtr session, out uint uid);

    [DllImport("libc")]
    private static extern uint getuid();

    [DllImport("libc")]
    private static extern void free(IntPtr memory);
}

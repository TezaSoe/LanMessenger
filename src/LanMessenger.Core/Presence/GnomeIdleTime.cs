using System.Runtime.InteropServices;

namespace LanMessenger.Core.Presence;

/// <summary>
/// Idle time on GNOME (X11 and Wayland), asked over the session's D-Bus with GLib, which every GNOME
/// desktop has. On another desktop the service is missing and the answer is null.
/// </summary>
internal sealed class GnomeIdleTime(TimeProvider clock)
{
    /// <summary>The caller must never wait long: it also runs when the user picks a status.</summary>
    private const int TimeoutMilliseconds = 500;

    /// <summary>After a failure the desktop is left alone for a while.</summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private nint _bus;
    private long? _failedAt;

    public double? GetSeconds()
    {
        lock (_gate)
        {
            if (_failedAt is { } failedAt && clock.GetElapsedTime(failedAt) < RetryAfter)
                return null;
            double? seconds = null;
            try { seconds = Ask(); }
            catch (Exception) { /* no GLib here */ }
            _failedAt = seconds is null ? clock.GetTimestamp() : null;
            return seconds;
        }
    }

    private double? Ask()
    {
        if (_bus != 0 && g_dbus_connection_is_closed(_bus) != 0)
        {
            g_object_unref(_bus);
            _bus = 0;
        }
        if (_bus == 0)
        {
            _bus = g_bus_get_sync(SessionBus, 0, out var busError);
            if (Failed(ref busError) || _bus == 0)
                return null;
            // By default GLib ends the whole process when the session bus goes away.
            g_dbus_connection_set_exit_on_close(_bus, 0);
        }

        var reply = g_dbus_connection_call_sync(_bus, "org.gnome.Mutter.IdleMonitor",
            "/org/gnome/Mutter/IdleMonitor/Core", "org.gnome.Mutter.IdleMonitor", "GetIdletime",
            0, 0, NoAutoStart, TimeoutMilliseconds, 0, out var error);
        if (Failed(ref error) || reply == 0)
            return null;
        try
        {
            if (Marshal.PtrToStringUTF8(g_variant_get_type_string(reply)) != "(t)")
                return null;
            var value = g_variant_get_child_value(reply, 0);
            try { return g_variant_get_uint64(value) / 1000.0; }
            finally { g_variant_unref(value); }
        }
        finally
        {
            g_variant_unref(reply);
        }
    }

    private static bool Failed(ref nint error)
    {
        if (error == 0)
            return false;
        g_error_free(error);
        error = 0;
        return true;
    }

    private const int SessionBus = 2;
    private const int NoAutoStart = 1;
    private const string Gio = "libgio-2.0.so.0";
    private const string GObject = "libgobject-2.0.so.0";
    private const string GLib = "libglib-2.0.so.0";

    [DllImport(Gio)]
    private static extern nint g_bus_get_sync(int type, nint cancellable, out nint error);

    [DllImport(Gio)]
    private static extern int g_dbus_connection_is_closed(nint connection);

    [DllImport(Gio)]
    private static extern void g_dbus_connection_set_exit_on_close(nint connection, int exit);

    [DllImport(Gio)]
    private static extern nint g_dbus_connection_call_sync(nint connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string busName, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string interfaceName, [MarshalAs(UnmanagedType.LPUTF8Str)] string method,
        nint parameters, nint replyType, int flags, int timeout, nint cancellable, out nint error);

    [DllImport(GObject)]
    private static extern void g_object_unref(nint value);

    [DllImport(GLib)]
    private static extern nint g_variant_get_type_string(nint value);

    [DllImport(GLib)]
    private static extern nint g_variant_get_child_value(nint value, nuint index);

    [DllImport(GLib)]
    private static extern ulong g_variant_get_uint64(nint value);

    [DllImport(GLib)]
    private static extern void g_variant_unref(nint value);

    [DllImport(GLib)]
    private static extern void g_error_free(nint error);
}

using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace LanMessenger.App.Services;

/// <summary>
/// Brings a window to the front on Linux, also out of the minimized state. A desktop such as GNOME
/// compares the time in the request with the user's last action and refuses an older one: it only
/// says "… is ready". Avalonia 12 sends the time of the last key press and leaves mouse clicks out, so a
/// click on Open was refused. This sends the same request with the current time of the X server.
/// </summary>
internal static class LinuxWindowActivator
{
    /// <summary>False when it does not apply or fails; the caller then uses the normal way.</summary>
    public static bool TryActivate(Window window)
    {
        if (!OperatingSystem.IsLinux())
            return false;
        try
        {
            return window.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle && Activate(handle.Handle);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Uses a connection of its own, so Avalonia's event queue is not touched.</summary>
    internal static bool Activate(nint window)
    {
        var display = XOpenDisplay(null);
        if (display == 0)
            return false;
        try
        {
            var root = XDefaultRootWindow(display);
            var message = new XClientMessage
            {
                Type = ClientMessage,
                Window = window,
                MessageType = XInternAtom(display, "_NET_ACTIVE_WINDOW", false),
                Format = 32,
                Source = 1, // an application
                Time = ServerTime(display, root)
            };
            var sent = XSendEvent(display, root, false, SubstructureNotifyMask | SubstructureRedirectMask, ref message);
            XSync(display, false);
            return sent != 0;
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    /// <summary>The X protocol reports the time only with an event, so a window of our own causes one.</summary>
    private static nint ServerTime(nint display, nint root)
    {
        var probe = XCreateSimpleWindow(display, root, -1, -1, 1, 1, 0, 0, 0);
        XSelectInput(display, probe, PropertyChangeMask);
        var name = XInternAtom(display, "_LANMESSENGER_TIME", false);
        XChangeProperty(display, probe, name, name, 8, 0, [0], 1);
        XWindowEvent(display, probe, PropertyChangeMask, out var changed);
        XDestroyWindow(display, probe);
        return changed.Time;
    }

    private const int ClientMessage = 33;
    private const nint SubstructureNotifyMask = 1 << 19;
    private const nint SubstructureRedirectMask = 1 << 20;
    private const nint PropertyChangeMask = 1 << 22;

    // Every X event fits into 24 C longs; Xlib reads and writes the whole union.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct XClientMessage
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nint Window;
        public nint MessageType;
        public int Format;
        public nint Source;
        public nint Time;
        public nint CurrentWindow;
        public fixed long Rest[16];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct XPropertyEvent
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nint Window;
        public nint Atom;
        public nint Time;
        public int State;
        public fixed long Rest[16];
    }

    private const string X11 = "libX11.so.6";

    [DllImport(X11)]
    private static extern nint XOpenDisplay([MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    [DllImport(X11)]
    private static extern int XCloseDisplay(nint display);

    [DllImport(X11)]
    private static extern nint XDefaultRootWindow(nint display);

    [DllImport(X11)]
    private static extern nint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, bool onlyIfExists);

    [DllImport(X11)]
    private static extern nint XCreateSimpleWindow(nint display, nint parent, int x, int y, uint width, uint height,
        uint borderWidth, nuint border, nuint background);

    [DllImport(X11)]
    private static extern int XDestroyWindow(nint display, nint window);

    [DllImport(X11)]
    private static extern int XSelectInput(nint display, nint window, nint mask);

    [DllImport(X11)]
    private static extern int XChangeProperty(nint display, nint window, nint property, nint type, int format,
        int mode, byte[] data, int count);

    [DllImport(X11)]
    private static extern int XWindowEvent(nint display, nint window, nint mask, out XPropertyEvent changed);

    [DllImport(X11)]
    private static extern int XSendEvent(nint display, nint window, bool propagate, nint mask, ref XClientMessage message);

    [DllImport(X11)]
    private static extern int XSync(nint display, bool discard);
}

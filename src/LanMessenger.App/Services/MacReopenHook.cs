using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace LanMessenger.App.Services;

/// <summary>
/// Last-resort hook for macOS "open the already running app again" (Dock icon, Finder, LaunchServices).
/// Avalonia surfaces that as <c>ActivationKind.Reopen</c>, fed by the NSApplicationDelegate method
/// <c>applicationShouldHandleReopen:hasVisibleWindows:</c>. When the runtime in use does not raise it,
/// this adds an override for exactly that method to the existing delegate object, calls our show path
/// and then forwards to whatever the delegate did before.
/// </summary>
/// <remarks>
/// Everything is best effort: the app works without it, so any failure is logged and ignored.
/// Set LANMESSENGER_MACOS_REOPEN_HOOK=0 to skip it.
/// </remarks>
internal static class MacReopenHook
{
    private const string DelegateHook = "applicationShouldHandleReopen:hasVisibleWindows:";

    private static Action? _onReopen;
    private static ILogger? _logger;
    private static IntPtr _originalImplementation;

    public static bool TryInstall(Action onReopen, ILogger? logger)
    {
        if (!OperatingSystem.IsMacOS())
            return false;
        if (Environment.GetEnvironmentVariable("LANMESSENGER_MACOS_REOPEN_HOOK") == "0")
        {
            logger?.LogInformation("Activation: macOS reopen hook disabled by LANMESSENGER_MACOS_REOPEN_HOOK=0.");
            return false;
        }

        try
        {
            var delegateObject = DelegateObject();
            if (delegateObject == IntPtr.Zero)
            {
                logger?.LogWarning("Activation: NSApplication has no delegate; cannot install the macOS reopen hook.");
                return false;
            }

            var selector = sel_registerName(DelegateHook);
            var superclass = object_getClass(delegateObject);
            _originalImplementation = class_getMethodImplementation(superclass, selector);

            var name = $"LanMessengerReopen_{Environment.ProcessId}_{Guid.NewGuid():N}";
            var subclass = objc_allocateClassPair(superclass, name, IntPtr.Zero);
            if (subclass == IntPtr.Zero)
            {
                logger?.LogWarning("Activation: objc_allocateClassPair failed; cannot install the macOS reopen hook.");
                return false;
            }

            var types = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "B@:@B" : "c@:@c";
            unsafe
            {
                var implementation = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, byte, byte>)&ShouldHandleReopen;
                if (!class_addMethod(subclass, selector, implementation, types))
                {
                    logger?.LogWarning("Activation: class_addMethod failed; cannot install the macOS reopen hook.");
                    return false;
                }
            }

            objc_registerClassPair(subclass);
            _onReopen = onReopen;
            _logger = logger;
            object_setClass(delegateObject, subclass);
            logger?.LogInformation(
                "Activation: macOS reopen hook installed on delegate {Delegate} (subclass {Subclass}).", superclass, name);
            return true;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Activation: macOS reopen hook could not be installed.");
            return false;
        }
    }

    private static IntPtr DelegateObject()
    {
        var nsApplication = objc_getClass("NSApplication");
        if (nsApplication == IntPtr.Zero)
            return IntPtr.Zero;
        var shared = IntPtr_objc_msgSend(nsApplication, sel_registerName("sharedApplication"));
        return shared == IntPtr.Zero ? IntPtr.Zero : IntPtr_objc_msgSend(shared, sel_registerName("delegate"));
    }

    [UnmanagedCallersOnly]
    private static byte ShouldHandleReopen(IntPtr self, IntPtr cmd, IntPtr sender, byte hasVisibleWindows)
    {
        try
        {
            _logger?.LogInformation("Activation: macOS applicationShouldHandleReopen (hasVisibleWindows={Visible}).",
                hasVisibleWindows != 0);
            _onReopen?.Invoke();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Activation: macOS reopen hook failed to show the window.");
        }

        // The hook only adds a show request; the delegate keeps the last word on the reply.
        if (_originalImplementation == IntPtr.Zero)
            return 1;
        try
        {
            unsafe
            {
                return ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, byte, byte>)_originalImplementation)(
                    self, cmd, sender, hasVisibleWindows);
            }
        }
        catch
        {
            return 1;
        }
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass")]
    private static extern IntPtr objc_getClass(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr IntPtr_objc_msgSend(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "object_getClass")]
    private static extern IntPtr object_getClass(IntPtr obj);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "object_setClass")]
    private static extern IntPtr object_setClass(IntPtr obj, IntPtr cls);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_allocateClassPair")]
    private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, IntPtr extraBytes);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_registerClassPair")]
    private static extern void objc_registerClassPair(IntPtr cls);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "class_addMethod")]
    private static extern bool class_addMethod(IntPtr cls, IntPtr selector, IntPtr implementation, string types);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "class_getMethodImplementation")]
    private static extern IntPtr class_getMethodImplementation(IntPtr cls, IntPtr selector);
}

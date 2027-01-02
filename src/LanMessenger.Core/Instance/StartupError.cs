using System.Net.Sockets;
using LanMessenger.Core.Security;

namespace LanMessenger.Core.Instance;

/// <summary>
/// Turns a failed start into a message a user can act on: which port is taken and where to change it.
/// </summary>
public static class StartupError
{
    public const string PortSettingHint = "Settings \u2192 Message port";

    public static string Describe(Exception exception, int? port)
    {
        if (IsAddressInUse(exception))
        {
            var number = port is null ? "the hub port" : $"port {port}";
            return $"Another program is already using {number}.\n\n" +
                   "If the other program is an older LAN Messenger (before single-instance support), " +
                   "it may still be running in the tray (Windows) or the menu bar (macOS): quit it there.\n\n" +
                   "If another user of this computer is signed in, LAN Messenger 1.1.0 or older may still be " +
                   "running in that account: quit it there.\n\n" +
                   $"Otherwise close that program, or choose a different port in {PortSettingHint} and start LAN Messenger again.";
        }

        if (exception is SecurityDataException)
            return exception.Message;

        return "The messenger could not start.\n\n" + exception.Message +
               "\n\nIf this keeps happening, check that no other program uses the message port in Settings.";
    }

    public static bool IsAddressInUse(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket && socket.SocketErrorCode == SocketError.AddressAlreadyInUse)
                return true;
            var message = current.Message;
            if (message.Contains("address already in use", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("Only one usage of each socket address", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

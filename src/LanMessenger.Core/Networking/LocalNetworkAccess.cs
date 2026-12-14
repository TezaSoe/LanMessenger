using System.Net.Sockets;

namespace LanMessenger.Core.Networking;

/// <summary>
/// macOS asks once per app identity for permission to reach the local network (System Settings >
/// Privacy &amp; Security > Local Network). When it is missing, discovery still works - multicast is
/// allowed - but every TCP connect to a peer fails at once with "No route to host" (EHOSTUNREACH),
/// which looks like an unreachable peer instead of a permission problem.
/// </summary>
public static class LocalNetworkAccess
{
    public const string BlockedHint =
        "macOS blocked local network access. Enable LAN Messenger in System Settings > " +
        "Privacy & Security > Local Network, then quit and reopen the app (a restart may be needed).";

    /// <summary>True for the socket errors macOS raises when the local-network permission is missing.</summary>
    public static bool IsHostUnreachable(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket && socket.SocketErrorCode is
                SocketError.HostUnreachable or SocketError.HostDown or SocketError.NetworkUnreachable or SocketError.NetworkDown)
                return true;
            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsHostUnreachable))
                return true;
        }
        return false;
    }

    public static string? HintFor(Exception? exception) => HintFor(exception, OperatingSystem.IsMacOS());

    /// <summary>The hint, or null when this is not a macOS local-network block.</summary>
    public static string? HintFor(Exception? exception, bool onMacOS) =>
        onMacOS && IsHostUnreachable(exception) ? BlockedHint : null;
}

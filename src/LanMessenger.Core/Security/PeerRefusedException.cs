namespace LanMessenger.Core.Security;

/// <summary>Why two nodes do not talk. The numbers travel over the network: never change one.</summary>
public enum PeerRefusal : byte
{
    /// <summary>The peer speaks another version of the connection check.</summary>
    Version = 1,
    /// <summary>A LAN key is set on one side only, or the keys differ.</summary>
    LanKey = 2,
    /// <summary>The key is not the one remembered for this node id.</summary>
    KeyChanged = 3,
    /// <summary>The listening side has not heard an announcement of the connecting one yet.</summary>
    Unknown = 4,
    /// <summary>Another node answered than the one that was called.</summary>
    WrongNode = 5,
    /// <summary>The peer has no encrypted connection (1.2.0 and older).</summary>
    NotEncrypted = 6
}

/// <summary>A connection that was ended before any message was exchanged. The message is for the user.</summary>
public sealed class PeerRefusedException(PeerRefusal reason, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public PeerRefusal Reason => reason;

    /// <summary>The refusal inside what HttpClient, WebSocket or SignalR made of it, or null.</summary>
    public static PeerRefusedException? In(Exception? error)
    {
        for (; error is not null; error = error.InnerException)
        {
            if (error is PeerRefusedException refused)
                return refused;
        }
        return null;
    }

    /// <summary>What this side found out by itself.</summary>
    internal static PeerRefusedException Here(PeerRefusal reason, string peerName, Exception? inner = null) => new(reason, reason switch
    {
        PeerRefusal.Version => $"{peerName} uses a version of LAN Messenger that does not fit this one. Update both computers.",
        PeerRefusal.LanKey => $"The LAN key here and the one of {peerName} do not match.",
        PeerRefusal.KeyChanged => $"The security key of {peerName} has changed, so nothing was sent or received.",
        PeerRefusal.WrongNode => $"Another computer answered at the address of {peerName}.",
        PeerRefusal.NotEncrypted => $"{peerName} has an older LAN Messenger without encryption. Update it on that computer.",
        _ => $"{peerName} did not accept the connection."
    }, inner);

    /// <summary>What the other side says. It is not proven, so it is only shown and decides nothing.</summary>
    internal static PeerRefusedException There(PeerRefusal reason, string peerName) => reason switch
    {
        PeerRefusal.Version or PeerRefusal.LanKey => Here(reason, peerName),
        PeerRefusal.KeyChanged => new(reason, $"{peerName} does not accept this computer, because its security key has changed."),
        PeerRefusal.Unknown => new(reason, $"{peerName} has not found this computer yet."),
        _ => new(PeerRefusal.Unknown, $"{peerName} did not accept the connection.")
    };
}

namespace LanMessenger.Core.Session;

/// <summary>Who uses the screen and keyboard of this computer now, seen from this app's user.</summary>
public enum SessionFront
{
    /// <summary>The state could not be read. Callers treat this as <see cref="Own"/>.</summary>
    Unknown,

    /// <summary>This app's user, also while the screen is locked.</summary>
    Own,

    /// <summary>Another user account has signed in and is in front (switch user).</summary>
    OtherUser,

    /// <summary>A sign-in screen, or a closed Remote Desktop window: nobody else needs the ports.</summary>
    Nobody
}

/// <summary>Tells whether the computer was switched to another user account; tests supply a fake.</summary>
public interface ISessionSource
{
    SessionFront Read();
}

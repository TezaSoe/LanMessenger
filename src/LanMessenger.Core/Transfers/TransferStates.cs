namespace LanMessenger.Core.Transfers;

/// <summary>
/// The state a transfer card can show, and what a saved row means once the app starts again.
/// Offers exist only in memory, so a card loaded from storage can never continue a transfer.
/// </summary>
/// <remarks>
/// Who sets what, in one place:
/// <list type="bullet">
/// <item>the sending side: <see cref="Offered"/>, <see cref="Cancelled"/> (its own cancel), and the
/// states it copies from the receiver's reports;</item>
/// <item>the receiving side: <see cref="Accepted"/>, <see cref="Downloading"/>, <see cref="Completed"/>,
/// <see cref="Declined"/>, <see cref="Skipped"/>, <see cref="Cancelled"/> (by itself) and
/// <see cref="Failed"/>;</item>
/// <item>either side, on its own clock: <see cref="Expired"/>, and <see cref="Gone"/> when the offer
/// is no longer held by the side that had it;</item>
/// <item>the app on start: <see cref="Gone"/>, <see cref="Interrupted"/> and <see cref="Unknown"/>
/// replace a saved row that could otherwise look live.</item>
/// </list>
/// </remarks>
public static class TransferStates
{
    /// <summary>Waiting for the receiver's answer; both sides can still cancel.</summary>
    public const string Offered = "offered";
    /// <summary>The receiver started the download.</summary>
    public const string Accepted = "accepted";
    /// <summary>Bytes are moving.</summary>
    public const string Downloading = "downloading";
    /// <summary>The receiver has the file and verified it.</summary>
    public const string Completed = "completed";
    /// <summary>The receiver said no.</summary>
    public const string Declined = "declined";
    /// <summary>The receiver skipped a file of a folder transfer.</summary>
    public const string Skipped = "skipped";
    /// <summary>"Cancelled" on the receiving side.</summary>
    public const string Cancelled = "cancelled";
    /// <summary>The sending side learns the receiver cancelled.</summary>
    public const string CancelledByReceiver = "cancelledByReceiver";
    /// <summary>The receiving side learns the sender pulled the offer back.</summary>
    public const string CancelledBySender = "cancelledBySender";
    /// <summary>Something went wrong; the receiver may resume, the sender may send it again.</summary>
    public const string Failed = "failed";
    /// <summary>The offer never reached the peer; the sender can retry it with the same id.</summary>
    public const string Undelivered = "undelivered";
    /// <summary>Nobody answered within the offer lifetime; final on both sides.</summary>
    public const string Expired = "expired";
    /// <summary>The offer no longer exists where it was held ("No longer available").</summary>
    public const string Gone = "gone";
    /// <summary>A received download that a restart cut off; the file may have arrived.</summary>
    public const string Interrupted = "interrupted";
    /// <summary>A sent transfer that a restart left unfinished; the receiver may hold the file.</summary>
    public const string Unknown = "unknown";

    /// <summary>A state nobody can move a card out of with a button: no action is offered.</summary>
    public static bool IsClosed(string state) => state is Gone or Expired or Interrupted or Unknown;

    /// <summary>
    /// The state a card shows for a row loaded from storage. Nothing in memory can continue a transfer
    /// from an earlier session, so a saved "offered" row can never be answered again, and a saved
    /// "accepted"/"downloading" row is reported honestly per direction.
    /// </summary>
    public static string AfterRestart(string savedState, bool isIncoming) => savedState switch
    {
        Offered => Gone,
        Accepted or Downloading => isIncoming ? Interrupted : Unknown,
        _ => savedState
    };
}

/// <summary>
/// The offering side answered 404: the offer it signed is no longer in its memory. Both sides show
/// "No longer available", and the raw HTTP response is never shown to the user.
/// </summary>
public sealed class TransferGoneException : IOException
{
    public TransferGoneException() : base("This offer is no longer available.") { }
}

/// <summary>What happened when the user accepted an offer or resumed a download.</summary>
public enum TransferStartOutcome
{
    /// <summary>The transfer is running.</summary>
    Started,
    /// <summary>The offer is no longer held here; the card shows "No longer available".</summary>
    OfferGone,
    /// <summary>The sender cannot be reached right now; the button stays so the user can try again.</summary>
    SenderOffline
}

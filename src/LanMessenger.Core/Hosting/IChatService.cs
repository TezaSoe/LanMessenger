using LanMessenger.Core.Hubs;
using LanMessenger.Core.Messaging;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Storage;

namespace LanMessenger.Core.Hosting;

/// <summary>Surface the desktop UI uses; keep it free of host details so it can be faked in tests.</summary>
public interface IChatService
{
    PeerInfo Self { get; }
    PeerRegistry Peers { get; }
    AppSettings Settings { get; }

    event EventHandler<PeerChange>? PeerChanged;
    event EventHandler<ChatMessage>? MessageReceived;
    event EventHandler<MessageStateChanged>? MessageStateChanged;
    event EventHandler<FileOfferDto>? FileOfferReceived;
    event EventHandler<TransferProgress>? TransferProgressChanged;

    /// <summary>The user's own reported presence changed (manual pick, automatic idle, or settings).</summary>
    event EventHandler? SelfStatusChanged { add { } remove { } }

    /// <summary>A peer started or stopped writing to this user.</summary>
    event EventHandler<PeerTyping>? PeerTypingChanged { add { } remove { } }

    /// <summary>A sentence about this computer's own connection for the status line; empty ends it.</summary>
    event EventHandler<string>? ConnectionNotice { add { } remove { } }

    /// <summary>Tells one peer that this user is writing or stopped. Only a hint: a failure is ignored.</summary>
    Task NotifyTypingAsync(string peerNodeId, bool typing) => Task.CompletedTask;

    /// <summary>
    /// Sends text to each peer. <paramref name="sentUtc"/> is the moment the user pressed Send, so the
    /// message keeps its place against the files of the same send; null means now.
    /// </summary>
    Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text,
        CancellationToken ct = default, DateTimeOffset? sentUtc = null);
    Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, CancellationToken ct = default);

    /// <summary>Older page for scroll-up paging; the fake in tests may fall back to the whole history.</summary>
    Task<IReadOnlyList<ChatMessage>> GetConversationPageAsync(string peerNodeId, DateTimeOffset before, int limit,
        CancellationToken ct = default) =>
        GetConversationAsync(peerNodeId, ct);

    Task<IReadOnlyList<ChatMessage>> SearchMessagesAsync(string query, string? peerNodeId = null, int limit = 200,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ChatMessage>>([]);

    Task<IReadOnlyList<ChatMessage>> GetConversationRangeAsync(string peerNodeId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default) =>
        GetConversationAsync(peerNodeId, ct);
    /// <summary>Every peer with a saved message or transfer, online or not, with its newest saved name.</summary>
    Task<IReadOnlyList<HistoryPeer>> GetHistoryPeersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<HistoryPeer>>([]);

    Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId, CancellationToken ct = default);

    /// <summary>
    /// Whether the transfer is held in memory in this session (live, or restored from the database at
    /// startup). A held row shows its real saved state; only an unheld one is mapped with
    /// <see cref="Transfers.TransferStates.AfterRestart"/>, because its offer cannot be acted on.
    /// </summary>
    bool IsTransferHeld(Guid transferId);

    /// <summary>Transfers inside [fromUtc, toUtcExclusive), oldest first.</summary>
    async Task<IReadOnlyList<TransferRecord>> GetTransferRangeAsync(string peerNodeId, DateTimeOffset fromUtc,
        DateTimeOffset toUtcExclusive, CancellationToken ct = default)
    {
        var fromMs = fromUtc.ToUnixTimeMilliseconds();
        var toMs = toUtcExclusive.ToUnixTimeMilliseconds();
        var all = await GetTransfersAsync(peerNodeId, ct).ConfigureAwait(false);
        return all.Where(t => t.TimestampUnixMs >= fromMs && t.TimestampUnixMs < toMs).ToList();
    }
    Task RetryPendingAsync(CancellationToken ct = default);
    Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default);
    Task RefreshPeersAsync(CancellationToken ct = default);
    Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default);
    /// <summary>
    /// Offers files to each peer. <paramref name="createdUtc"/> is the send time the sender already
    /// used for its text, so both sides order the card the same way; null means now.
    /// <paramref name="onMissingSource"/> is called for each attached path that is gone at send time,
    /// with the name the receiver would have seen, so the user is told instead of the file vanishing.
    /// </summary>
    Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds, IEnumerable<string> paths,
        CancellationToken ct = default, DateTimeOffset? createdUtc = null, Action<string>? onMissingSource = null);
    Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default);
    Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default);
    Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>
    /// Accepts an offer and says whether it could start. An offer that is no longer held here comes
    /// back as <see cref="Transfers.TransferStartOutcome.OfferGone"/>, so the card can say
    /// "No longer available" instead of sitting at "Downloading 0%".
    /// </summary>
    async Task<Transfers.TransferStartOutcome> TryAcceptFileOfferAsync(Guid transferId, CancellationToken ct = default)
    {
        await AcceptFileOfferAsync(transferId, ct).ConfigureAwait(false);
        return Transfers.TransferStartOutcome.Started;
    }

    /// <summary>The same outcome for a resumed download; a missing offer is handled like accept.</summary>
    async Task<Transfers.TransferStartOutcome> TryResumeTransferAsync(Guid transferId, CancellationToken ct = default)
    {
        await ResumeTransferAsync(transferId, ct).ConfigureAwait(false);
        return Transfers.TransferStartOutcome.Started;
    }
    void CancelTransfer(Guid transferId);
    Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default);

    /// <summary>
    /// Retries an undelivered offer with the same transfer id and a fresh lifetime; true when the peer
    /// received it. The card follows the progress events either way.
    /// </summary>
    Task<bool> RetryFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.FromResult(false);
    Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default);

    /// <summary>Sets the presence mode and announces the change to the peers at once.</summary>
    Task SetPresenceModeAsync(Presence.PresenceMode mode, CancellationToken ct = default);
}

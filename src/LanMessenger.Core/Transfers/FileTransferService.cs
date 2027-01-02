using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;
using LanMessenger.Core.Storage;

namespace LanMessenger.Core.Transfers;

public sealed class FileTransferService : IAsyncDisposable
{
    private sealed record ServedFile(string FileId, string FullPath, string RelativePath, long Size,
        long LastWriteTicks, string Sha256, string Token);

    private sealed class OutgoingTransfer
    {
        public required Guid TransferId { get; init; }
        public required string PeerNodeId { get; init; }
        public required FileOfferDto Offer { get; set; }
        public required IReadOnlyList<ServedFile> Files { get; init; }
        public DateTimeOffset ExpiresUtc { get; set; }
        public bool Accepted { get; set; }
        public bool Declined { get; set; }
        public bool Undelivered { get; set; }
    }

    private sealed record PendingCancel(string PeerNodeId, FileOfferDto Offer, DateTimeOffset ExpiresUtc);

    private sealed class IncomingTransfer
    {
        public required FileOfferDto Offer { get; init; }
        public required string DestinationRoot { get; init; }
        public CancellationTokenSource Cancellation { get; } = new();
        public Task? Task { get; set; }

        /// <summary>
        /// The user answered this card (accepted, resumed, or it came back from a restart no longer
        /// unanswered). Only an unanswered offer may expire.
        /// </summary>
        public bool Answered { get; set; }

        /// <summary>The cancellation came from <see cref="PauseDownloadsAsync"/>, not from the user.</summary>
        public volatile bool Paused;

        /// <summary>Planned target and finished flag of each file, kept in memory across resumes.</summary>
        public Dictionary<string, IncomingFileState> Files { get; } = new(StringComparer.Ordinal);
        public string CurrentState = "offered";
        public string? CurrentError;
        public long CurrentBytes;
    }

    private sealed record IncomingFileState(string? LocalPath, bool IsCompleted);

    /// <summary>Carries the access token of a file. Not in the address, which ends up in logs more easily.</summary>
    internal const string TokenHeader = "X-LanMessenger-Token";

    private readonly MessengerOptions _options;
    private readonly NodeIdentity _identity;
    private readonly PeerRegistry _peers;
    private readonly HubConnectionPool _connections;
    private readonly NodeEvents _events;
    private readonly ILogger<FileTransferService> _logger;
    private readonly HttpClient _http;
    private readonly Func<Exception, string?> _localNetworkHint;
    private readonly ConcurrentDictionary<Guid, OutgoingTransfer> _outgoing = new();
    private readonly ConcurrentDictionary<Guid, PendingCancel> _pendingCancels = new();
    private readonly ConcurrentDictionary<Guid, IncomingTransfer> _incoming = new();
    /// <summary>Final states already reported for a transfer; later events must not overwrite them.</summary>
    private readonly ConcurrentDictionary<Guid, string> _finalStates = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastStatusSent = new();
    private readonly SemaphoreSlim _persistGate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, long> _persistSeq = new();
    private long _persistCounter;
    private readonly object _writeLock = new();
    private Task _writeTail = Task.CompletedTask;
    private readonly object _statusLock = new();
    /// <summary>The last queued status per peer: reports to one peer stay in order, and a peer that
    /// does not answer never delays the reports to another.</summary>
    private readonly Dictionary<string, Task> _statusTails = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private readonly ITransferStore? _store;
    private readonly ILogger? _log;
    private Task? _expiryLoop;

    /// <summary>
    /// Asked when a received file or folder name already exists. Without a resolver the
    /// transfer keeps both copies rather than overwriting anything.
    /// </summary>
    public Func<NameConflictRequest, CancellationToken, Task<NameConflictDecision>>? ConflictResolver { get; set; }

    public FileTransferService(MessengerOptions options, NodeIdentity identity, PeerRegistry peers,
        HubConnectionPool connections, SecureConnector connector, NodeEvents events, ILogger<FileTransferService> logger,
        ITransferStore? transferStore = null, HttpMessageHandler? httpHandler = null,
        Func<Exception, string?>? localNetworkHint = null)
    {
        _options = options;
        _identity = identity;
        _peers = peers;
        _connections = connections;
        _events = events;
        _logger = logger;
        _log = logger;
        _store = transferStore;
        _localNetworkHint = localNetworkHint ?? LocalNetworkAccess.HintFor;
        _http = new HttpClient(httpHandler ??
            connector.CreateHandler(peers.Find))
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        _events.FileOfferReceived += OnOfferReceived;
        _events.FileOfferAnswered += OnOfferAnswered;
        _events.TransferCancelled += OnTransferCancelledBySender;
        _events.TransferStatusReceived += OnTransferStatus;
        _peers.Changed += OnPeerChanged;
    }

    public event EventHandler<TransferProgress>? ProgressChanged;
    public event EventHandler<FileOfferDto>? OfferReceived;

    public void Start()
    {
        _expiryLoop ??= Task.Run(() => ExpiryLoopAsync(_cts.Token));
    }

    private void OnOfferReceived(object? sender, FileOfferDto offer)
    {
        // A transfer id already in use never opens a second card, whoever sends the offer: the
        // id is the key of every card, row and download URL, so an overwrite could impersonate
        // or silently replace an earlier transfer. That includes an outgoing card of our own and a
        // row only the database still has (a finished card is not restored, but its id is taken).
        // The check is synchronous so the hub's order holds: an offer and the cancel that follows
        // it are handled in the order they arrived.
        if (_incoming.TryGetValue(offer.TransferId, out var known))
        {
            if (known.Offer.FromNodeId == offer.FromNodeId)
            {
                // The sender asks again after it was away. An offer that still waits for an answer
                // has nothing to report yet; every other state may be one the sender missed.
                if (known.CurrentState != TransferStates.Offered)
                    NotifySender(known.Offer, known.Offer.Title, known.CurrentBytes, known.CurrentState,
                        known.CurrentError);
            }
            else
            {
                _logger.LogWarning("Offer {TransferId} from {PeerNodeId} ignored: the transfer id belongs to another peer.",
                    offer.TransferId, offer.FromNodeId);
            }
            return;
        }
        if (offer.LifetimeSeconds is { } lifetimeSeconds)
        {
            var receivedAt = _options.TimeProvider.GetUtcNow();
            offer = offer with
            {
                ExpiresUtc = lifetimeSeconds is <= 0 or > MaxLifetimeSeconds
                    ? DateTimeOffset.MaxValue
                    : receivedAt.AddSeconds(lifetimeSeconds)
            };
        }
        if (IsTransferIdTaken(offer.TransferId) ||
            !_incoming.TryAdd(offer.TransferId, new IncomingTransfer
            {
                Offer = offer,
                DestinationRoot = _options.DownloadDirectory
            }))
        {
            _logger.LogInformation("Offer {TransferId} from {PeerNodeId} opens no card: the transfer id is already in use.",
                offer.TransferId, offer.FromNodeId);
            // A declined, finished or expired card is only in the database. Behind the pending writes,
            // so that the answer is the state this card really ended in.
            QueueWrite($"answer the repeated offer {offer.TransferId}", () => AnswerFromStoreAsync(offer));
            return;
        }

        _logger.LogInformation(
            "Offer {TransferId} from {PeerNodeId} ({PeerName}) received: {Title} ({FileCount} file(s)); " +
            "stored against that sender's conversation.",
            offer.TransferId, offer.FromNodeId, offer.FromName, offer.Title, offer.Files.Count);

        // Persist the offer immediately. The timeline is rebuilt from these rows, so an offer that
        // arrives while its conversation is closed (or after a restart) must not be dropped: it is
        // keyed by the sender's node id, not by whichever conversation happens to be open.
        if (_store is not null)
            PersistSnapshot(offer, isIncoming: true, 0, "offered", null, null);

        OfferReceived?.Invoke(this, offer);
    }

    /// <summary>Tells a sender that offers a closed transfer again how it ended here.</summary>
    private async Task AnswerFromStoreAsync(FileOfferDto offer)
    {
        if (_store is null)
            return;
        var record = await _store.GetAsync(offer.TransferId).ConfigureAwait(false);
        if (record is null || !record.IsIncoming || record.PeerNodeId != offer.FromNodeId ||
            record.State is not (TransferStates.Completed or TransferStates.Declined or TransferStates.Skipped
                or TransferStates.Failed or TransferStates.Cancelled or TransferStates.Expired or TransferStates.Gone) ||
            _peers.Find(offer.FromNodeId) is not { } peer)
            return;
        SendStatus(peer, new TransferStatus
        {
            TransferId = record.Id,
            FromNodeId = _identity.NodeId,
            State = record.State,
            FileName = record.Title,
            BytesTransferred = record.BytesTransferred,
            TotalBytes = record.TotalBytes,
            Error = record.Error
        });
    }

    private bool IsTransferIdTaken(Guid transferId)
    {
        if (_outgoing.ContainsKey(transferId) || _incoming.ContainsKey(transferId))
            return true;
        if (_store is null)
            return false;
        try
        {
            return _store.Contains(transferId);
        }
        catch (Exception ex)
        {
            // A database that cannot answer must not cost us a legitimate offer; the in-memory
            // checks above still stop the duplicates this process knows about.
            _logger.LogWarning(ex, "Could not check whether transfer {TransferId} is already stored", transferId);
            return false;
        }
    }

    private void OnOfferAnswered(object? sender, FileOfferResponse response)
    {
        if (!_outgoing.TryGetValue(response.TransferId, out var transfer) ||
            transfer.PeerNodeId != response.FromNodeId)
            return;

        transfer.Accepted = response.Accepted;
        transfer.Declined = !response.Accepted;
        // Same path as any other state change: the card updates, the peer is known, and the row in
        // SQLite survives a restart instead of sitting at "offered" forever.
        Report(transfer.Offer, transfer.Offer.Title, 0, response.Accepted ? "accepted" : "declined");
    }

    public async Task<FileOfferDto?> SendFilesAsync(PeerInfo peer, IReadOnlyList<string> paths,
        CancellationToken ct = default, DateTimeOffset? createdUtc = null,
        Action<string>? onMissingSource = null)
    {
        var files = new List<ServedFile>();
        var entries = new List<FileEntryDto>();
        var transferId = Guid.NewGuid();

        foreach (var path in paths)
        {
            var expanded = Expand(path).ToList();
            if (expanded.Count == 0)
            {
                // Attached but gone before Send: name it instead of dropping it without a word.
                onMissingSource?.Invoke(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)));
                continue;
            }
            foreach (var (fullPath, relative) in expanded)
            {
                if (files.Count >= 1000)
                    throw new InvalidOperationException("A transfer may contain at most 1000 files.");

                var info = new FileInfo(fullPath);
                if (!info.Exists)
                {
                    onMissingSource?.Invoke(relative);
                    continue;
                }

                var sha = await ComputeSha256Async(fullPath, ct).ConfigureAwait(false);
                var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
                    .Replace('+', '-').Replace('/', '_').TrimEnd('=');
                var file = new ServedFile(Guid.NewGuid().ToString("N"), fullPath, relative, info.Length,
                    TruncateToSeconds(info.LastWriteTimeUtc), sha, token);
                files.Add(file);
                entries.Add(new FileEntryDto(file.FileId, file.RelativePath, file.Size, file.Sha256, file.Token));
            }
        }

        if (files.Count == 0)
            return null;

        var title = paths.Count == 1 && Directory.Exists(paths[0])
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0]))
            : files.Count == 1
                ? Path.GetFileName(files[0].FullPath)
                : $"{files.Count} files";

        var offer = new FileOfferDto
        {
            TransferId = transferId,
            FromNodeId = _identity.NodeId,
            FromName = _options.UserName,
            Title = string.IsNullOrWhiteSpace(title) ? "Transfer" : title,
            Files = entries,
            TotalBytes = files.Sum(f => f.Size),
            ExpiresUtc = OfferExpiry(_options.TimeProvider.GetUtcNow(), _options.OfferLifetime),
            LifetimeSeconds = _options.OfferLifetime <= TimeSpan.Zero ? 0 : (long)_options.OfferLifetime.TotalSeconds,
            CreatedUtc = TruncateToMilliseconds(createdUtc ?? _options.TimeProvider.GetUtcNow())
        };

        _outgoing[transferId] = new OutgoingTransfer
        {
            TransferId = transferId,
            PeerNodeId = peer.NodeId,
            Offer = offer,
            Files = files,
            ExpiresUtc = offer.ExpiresUtc
        };

        try
        {
            var connection = await _connections.GetAsync(peer, ct).ConfigureAwait(false);
            await connection.InvokeAsync("OfferFile", [offer], ct).ConfigureAwait(false);
            _log?.LogInformation("Offer {TransferId} to {PeerNodeId} ({Title}, {Files} file(s), {Bytes} bytes) delivered.",
                transferId, peer.NodeId, offer.Title, files.Count, offer.TotalBytes);
        }
        catch (Exception ex)
        {
            var reason = DescribeUndelivered(ex);
            _log?.LogInformation("Offer {TransferId} to {PeerNodeId} ({Title}) FAILED to deliver: {Reason}",
                transferId, peer.NodeId, offer.Title, reason);
            if (_outgoing.TryGetValue(transferId, out var failed))
                failed.Undelivered = true;
            Report(offer, offer.Title, 0, TransferStates.Undelivered, reason, notify: false);
            return offer;
        }

        Report(offer, offer.Title, 0, "offered",
            localPath: files.Count == 1 && !offer.Files[0].RelativePath.Contains('/') &&
                       !offer.Files[0].RelativePath.Contains('\\')
                ? files[0].FullPath
                : null);

        return offer;
    }

    public async Task<TransferStartOutcome> AcceptAsync(Guid transferId, string? destinationRoot = null,
        CancellationToken ct = default)
    {
        if (!_incoming.TryGetValue(transferId, out var incoming))
        {
            // The offer is only held in memory: if it is gone the card must say so and stay that way
            // after a reload instead of sitting at "Downloading 0%".
            await MarkStoredGoneAsync(transferId).ConfigureAwait(false);
            return TransferStartOutcome.OfferGone;
        }
        if (incoming.Task is not null)
            return TransferStartOutcome.Started;

        var peer = _peers.Find(incoming.Offer.FromNodeId);
        if (peer is null)
            return TransferStartOutcome.SenderOffline;

        if (destinationRoot is not null)
        {
            var replacement = new IncomingTransfer { Offer = incoming.Offer, DestinationRoot = destinationRoot };
            foreach (var (fileId, file) in incoming.Files)
                replacement.Files[fileId] = file;
            incoming = replacement;
        }
        incoming.Answered = true;
        _incoming[transferId] = incoming;

        // The hub connect and the answer both leave the UI thread: a slow connect must not
        // freeze the window, and a sender that never answers fails the transfer. The cancel token
        // is linked in so "Cancel" during the connect is prompt and still reaches the sender.
        incoming.Task = Task.Run(async () =>
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(
                ct, incoming.Cancellation.Token);
            var connectToken = connectCts.Token;
            try
            {
                var connection = await _connections.GetAsync(peer, connectToken).ConfigureAwait(false);
                await connection.InvokeAsync("RespondToOffer", [transferId, _identity.NodeId, true], connectToken).ConfigureAwait(false);
                await DownloadAsync(incoming).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (incoming.Cancellation.IsCancellationRequested)
            {
                // Quitting the app is not a user cancel: leave the snapshot as it was so the sender
                // does not see "Cancelled by the receiver" and the card can resume after a restart.
                if (_disposed)
                    return;
                if (incoming.Paused)
                {
                    Report(incoming.Offer, incoming.Offer.Title, 0, TransferStates.Failed, PausedText);
                    return;
                }
                // Cancelled while connecting: report it as a cancel, not as a dead sender, so the
                // sender's card reads "Cancelled by the receiver" instead of staying "Offered".
                Report(incoming.Offer, incoming.Offer.Title, 0, "cancelled");
            }
            catch (Exception ex)
            {
                Report(incoming.Offer, incoming.Offer.Title, 0, "failed",
                    PeerRefusedException.In(ex)?.Message ?? "Sender did not respond.");
            }
        }, CancellationToken.None);
        return TransferStartOutcome.Started;
    }

    public async Task RejectAsync(Guid transferId, CancellationToken ct = default)
    {
        if (!_incoming.TryGetValue(transferId, out var incoming))
            return;

        try
        {
            if (_peers.Find(incoming.Offer.FromNodeId) is { } peer)
            {
                var connection = await _connections.GetAsync(peer, ct).ConfigureAwait(false);
                await connection.InvokeAsync("RespondToOffer", [transferId, _identity.NodeId, false], ct)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The sender may already be gone (or never reachable). The decline still stands here:
            // the offer is dropped and saved as declined, and a late sender cancel can restate it.
            _log?.LogInformation("Decline of {TransferId} not delivered: {Message}", transferId, ex.Message);
        }
        finally
        {
            // Persist the decline against the receiver's own timeline; the answer above already told
            // the sender, so no extra status message goes back over the wire.
            Report(incoming.Offer, incoming.Offer.Title, 0, "declined", notify: false);
            _incoming.TryRemove(transferId, out _);
        }
    }

    /// <summary>
    /// Sends an undelivered offer again with the same transfer id and a fresh lifetime. The source
    /// files are checked first; a missing or changed one leaves the card undelivered with the reason.
    /// Returns the offer when the peer received it, otherwise null.
    /// </summary>
    public async Task<FileOfferDto?> RetryOfferAsync(Guid transferId, CancellationToken ct = default)
    {
        // Only an offer the peer never received: one it knows would be answered with its old state.
        if (!_outgoing.TryGetValue(transferId, out var outgoing) || !outgoing.Undelivered)
            return null;
        _finalStates.TryRemove(transferId, out _);
        var now = _options.TimeProvider.GetUtcNow();
        foreach (var file in outgoing.Files)
        {
            try
            {
                using var stream = OpenSource(outgoing, file);
            }
            catch (SourceFileProblemException problem)
            {
                var text = SourceFileProblems.Describe(problem.Problem, problem.RelativePath,
                    severalFiles: outgoing.Files.Count > 1);
                Report(outgoing.Offer, outgoing.Offer.Title, 0, TransferStates.Undelivered, text, notify: false);
                return null;
            }
        }
        var peer = _peers.Find(outgoing.PeerNodeId);
        var expires = OfferExpiry(now, _options.OfferLifetime);
        var retried = outgoing.Offer with
        {
            ExpiresUtc = expires,
            LifetimeSeconds = _options.OfferLifetime <= TimeSpan.Zero ? 0 : (long)_options.OfferLifetime.TotalSeconds
        };
        outgoing.Offer = retried;
        outgoing.ExpiresUtc = expires;
        outgoing.Undelivered = false;
        outgoing.Accepted = false;
        outgoing.Declined = false;
        if (peer is null)
        {
            outgoing.Undelivered = true;
            Report(retried, retried.Title, 0, TransferStates.Undelivered, "Peer is offline.", notify: false);
            return null;
        }
        try
        {
            var connection = await _connections.GetAsync(peer, ct).ConfigureAwait(false);
            await connection.InvokeAsync("OfferFile", new object?[] { retried }, ct).ConfigureAwait(false);
            Report(retried, retried.Title, 0, TransferStates.Offered, notify: false);
            return retried;
        }
        catch (Exception ex)
        {
            outgoing.Undelivered = true;
            var reason = _localNetworkHint(ex) ?? DescribeUndelivered(ex);
            Report(retried, retried.Title, 0, TransferStates.Undelivered, reason, notify: false);
            return null;
        }
    }

    /// <summary>
    /// SignalR reports a connection that closes during a call as a cancelled task, and "A task was
    /// canceled" tells the user nothing.
    /// </summary>
    private static string DescribeUndelivered(Exception ex) => ex is OperationCanceledException
        ? "Offer could not be delivered: the connection to the peer was closed."
        : $"Offer could not be delivered: {ex.Message}";

    private void OnPeerChanged(object? sender, PeerChange change)
    {
        if (change.Removed || !change.IsNew)
            return;
        _ = Task.Run(() => ResendOnPeerOnlineAsync(change.Peer));
    }

    /// <summary>Longer lifetimes than ten years count as "no limit".</summary>
    private const long MaxLifetimeSeconds = 10L * 365 * 24 * 60 * 60;

    /// <summary>What is left of an offer's lifetime, in the form <see cref="FileOfferDto.LifetimeSeconds"/> has.</summary>
    internal static long RemainingLifetimeSeconds(DateTimeOffset expiresUtc, DateTimeOffset now)
    {
        var left = (expiresUtc - now).TotalSeconds;
        return left > MaxLifetimeSeconds ? 0 : Math.Max(1, (long)Math.Ceiling(left));
    }

    /// <summary>
    /// Offers everything this peer may still act on again. It opens a card only where the first offer
    /// never arrived; otherwise the peer answers with its state, which corrects a decline, a
    /// completion or a cancel that was reported while this side was closed.
    /// </summary>
    private async Task ResendOnPeerOnlineAsync(PeerInfo peer)
    {
        var now = _options.TimeProvider.GetUtcNow();
        foreach (var outgoing in _outgoing.Values.ToList())
        {
            if (outgoing.PeerNodeId != peer.NodeId || outgoing.Declined || outgoing.Undelivered ||
                (!outgoing.Accepted && outgoing.ExpiresUtc <= now))
                continue;
            // "failed" and "cancelled by the receiver" can have moved on: the receiver may resume.
            if (_finalStates.TryGetValue(outgoing.TransferId, out var final) &&
                final is not (TransferStates.Failed or TransferStates.CancelledByReceiver))
                continue;
            try
            {
                var connection = await _connections.GetAsync(peer, _cts.Token).ConfigureAwait(false);
                var again = outgoing.Offer with
                {
                    LifetimeSeconds = RemainingLifetimeSeconds(outgoing.ExpiresUtc, now)
                };
                await connection.InvokeAsync("OfferFile", new object?[] { again }, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not resend offer {TransferId} to {Peer}", outgoing.TransferId, peer.UserName);
            }
        }
        foreach (var (transferId, pending) in _pendingCancels.ToList())
        {
            if (pending.PeerNodeId != peer.NodeId)
                continue;
            if (pending.ExpiresUtc <= now)
            {
                _pendingCancels.TryRemove(transferId, out _);
                continue;
            }
            try
            {
                var connection = await _connections.GetAsync(peer, _cts.Token).ConfigureAwait(false);
                await connection.InvokeAsync("CancelTransfer", [transferId, _identity.NodeId], _cts.Token).ConfigureAwait(false);
                _pendingCancels.TryRemove(transferId, out _);
                ForgetTokensOfDeliveredCancel(transferId);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not resend cancel {TransferId} to {Peer}", transferId, peer.UserName);
            }
        }
    }

    /// <summary>
    /// A cancelled offer keeps its tokens in the database until the peer has heard of the cancel;
    /// that is how <see cref="RestoreAsync"/> knows which cancels are still to be sent.
    /// </summary>
    private void ForgetTokensOfDeliveredCancel(Guid transferId)
    {
        if (_store is not null)
            QueueWrite($"clear the access tokens of {transferId}",
                () => _store.ClearAccessTokensAsync(transferId, CancellationToken.None));
    }

    /// <summary>
    /// Receiver-side cancel. Before accepting (no download running) it behaves like Reject: the
    /// sender is told and the decline is saved here. While connecting or downloading it stops the
    /// download; the download task then reports the final "cancelled" state on both sides.
    /// </summary>
    public async Task CancelAsync(Guid transferId, CancellationToken ct = default)
    {
        if (!_incoming.TryGetValue(transferId, out var incoming))
            return;

        if (incoming.Task is null || incoming.Task.IsCompleted)
        {
            // Not accepted yet (or already finished): cancelling an unanswered offer is a decline.
            await RejectAsync(transferId, ct).ConfigureAwait(false);
            return;
        }
        incoming.Cancellation.Cancel();
    }

    /// <summary>Shown on both cards when the other app was closed or the network went away.</summary>
    internal const string ConnectionLostText = "The connection was lost before the file was complete.";

    /// <summary>Shown on both cards of a download that a user switch stopped.</summary>
    internal const string PausedText = "Interrupted: the receiving computer was switched to another user.";

    /// <summary>
    /// Stops the running downloads before this node goes offline. The cards offer Resume and the data
    /// received so far is kept. Waits at most <paramref name="limit"/> for the senders to be told.
    /// </summary>
    public async Task PauseDownloadsAsync(TimeSpan limit)
    {
        var running = _incoming.Values.Where(i => i.Task is { IsCompleted: false }).ToList();
        if (running.Count == 0)
            return;
        foreach (var incoming in running)
        {
            incoming.Paused = true;
            await incoming.Cancellation.CancelAsync().ConfigureAwait(false);
        }

        using var timeout = new CancellationTokenSource(limit);
        try
        {
            await Task.WhenAll(running.Select(i => i.Task!)).WaitAsync(timeout.Token).ConfigureAwait(false);
            Task[] reports;
            lock (_statusLock)
                reports = [.. _statusTails.Values];
            await Task.WhenAll(reports).WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* the peers learn it when they ask again */ }
    }

    public void Cancel(Guid transferId)
    {
        // Fire-and-forget: before accepting, cancelling behaves like Reject (the sender is told and
        // the decline is saved); while downloading it only trips the cancellation token, and the
        // download task reports the final "cancelled" state on both sides.
        _ = CancelAsync(transferId);
    }

    /// <summary>
    /// Sender-side cancel for an outgoing offer or in-progress upload. If the peer can be reached the
    /// cancel is delivered; if not, the item is failed here with the reason so it never sits at
    /// "offered" with no explanation, and the peer (if it later accepts) fails on its own expiry.
    /// </summary>
    public async Task CancelOutgoingAsync(Guid transferId, CancellationToken ct = default)
    {
        if (!_outgoing.TryGetValue(transferId, out var outgoing))
            return;

        var delivered = false;
        try
        {
            var peer = _peers.Find(outgoing.PeerNodeId);
            if (peer is not null)
            {
                var connection = await _connections.GetAsync(peer, ct).ConfigureAwait(false);
                await connection.InvokeAsync("CancelTransfer", [transferId, _identity.NodeId], ct)
                    .ConfigureAwait(false);
                delivered = true;
            }
            _log?.LogInformation("Outgoing transfer {TransferId} to {PeerNodeId} cancelled by the sender.",
                transferId, outgoing.PeerNodeId);
        }
        catch (Exception ex)
        {
            _log?.LogInformation("Outgoing transfer {TransferId} to {PeerNodeId}: cancel not delivered ({Message}); marked failed locally.",
                transferId, outgoing.PeerNodeId, ex.Message);
        }
        finally
        {
            if (delivered)
                _pendingCancels.TryRemove(transferId, out _);
            else if (outgoing.ExpiresUtc > _options.TimeProvider.GetUtcNow())
                _pendingCancels[transferId] = new PendingCancel(outgoing.PeerNodeId, outgoing.Offer, outgoing.ExpiresUtc);
            // Report before dropping the entry: PersistSnapshot and the progress event need the
            // outgoing row to know the peer, and the sender's timeline is rebuilt from that row.
            if (_outgoing.TryGetValue(transferId, out var removed))
                Report(removed.Offer, removed.Offer.Title, 0, "cancelled", "Cancelled by you");
            _outgoing.TryRemove(transferId, out _);
            if (delivered)
                ForgetTokensOfDeliveredCancel(transferId);
        }
    }

    public async Task<TransferStartOutcome> ResumeAsync(Guid transferId, CancellationToken ct = default)
    {
        if (!_incoming.TryGetValue(transferId, out var incoming))
        {
            // A resume of an offer that is no longer held ends the same way as accept: the card says
            // "No longer available" and stays that way after a reload.
            await MarkStoredGoneAsync(transferId).ConfigureAwait(false);
            return TransferStartOutcome.OfferGone;
        }
        if (incoming.Task is not null && !incoming.Task.IsCompleted)
            return TransferStartOutcome.Started;

        // Nothing can resume without the sender, so leave the card and its Resume button as they are
        // and let the user try again instead of turning the card into a failure.
        if (_peers.Find(incoming.Offer.FromNodeId) is null)
            return TransferStartOutcome.SenderOffline;

        if (incoming.Cancellation.IsCancellationRequested)
        {
            var replacement = new IncomingTransfer
            {
                Offer = incoming.Offer,
                DestinationRoot = incoming.DestinationRoot,
                Answered = true
            };
            foreach (var (fileId, file) in incoming.Files)
                replacement.Files[fileId] = file;
            _incoming[transferId] = replacement;
            incoming = replacement;
        }

        // The user explicitly resumed a self-cancelled or failed download, so the earlier final
        // state stops blocking reports: the download must be able to move the card back to
        // "downloading" and on to its new final state. It is answered for good: never expires.
        incoming.Answered = true;
        _finalStates.TryRemove(transferId, out _);

        incoming.Task = DownloadAsync(incoming);
        await Task.CompletedTask.ConfigureAwait(false);
        return TransferStartOutcome.Started;
    }

    private async Task DownloadAsync(IncomingTransfer incoming)
    {
        var offer = incoming.Offer;
        var peer = _peers.Find(offer.FromNodeId);
        if (peer is null)
        {
            Report(offer, offer.Title, 0, "failed", "Sender is offline");
            return;
        }

        // Received files keep a stable, findable layout: <root>/<sender>/<receive date>/<name>.
        // The date is the local receive date, and name conflicts are resolved inside that folder.
        var receiveDate = _options.TimeProvider.GetLocalNow()
            .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var destination = Path.Combine(incoming.DestinationRoot, SanitizeSegment(peer.UserName), receiveDate);
        long totalReceived = 0;
        string? savedPath = null;

        try
        {
            if (incoming.Files.Count == 0 && _store is not null)
            {
                try
                {
                    var stored = await _store.GetAsync(offer.TransferId, CancellationToken.None).ConfigureAwait(false);
                    if (stored is not null)
                        foreach (var file in stored.Files)
                            incoming.Files[file.FileId] = new IncomingFileState(file.LocalPath, file.IsCompleted);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not read saved file targets for {TransferId}", offer.TransferId);
                }
            }

            if (FirstSavedTarget(offer, incoming.Files) is { } firstSaved)
                destination = TransferDestination(offer, incoming.Files, firstSaved);

            Directory.CreateDirectory(destination);
            var completedExisting = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in offer.Files)
            {
                if (incoming.Files.TryGetValue(entry.FileId, out var saved) &&
                    saved.IsCompleted && saved.LocalPath is not null && File.Exists(saved.LocalPath))
                {
                    completedExisting.Add(entry.FileId);
                    totalReceived += entry.SizeBytes;
                    savedPath = saved.LocalPath;
                }
            }

            var planned = new Dictionary<string, (string Relative, string Target)>(StringComparer.Ordinal);
            var needsPlan = offer.Files
                .Where(e => !completedExisting.Contains(e.FileId))
                .Where(e => !incoming.Files.TryGetValue(e.FileId, out var s) || s.LocalPath is null)
                .ToList();
            if (needsPlan.Count > 0)
            {
                var layout = await PlanLayoutAsync(offer, destination, incoming.Cancellation.Token, needsPlan)
                    .ConfigureAwait(false);
                foreach (var (entry, relative) in layout)
                    planned[entry.FileId] = (relative, SafeCombine(destination, relative));
            }

            var pending = new List<(FileEntryDto Entry, string Relative, string Target)>();
            var targets = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in offer.Files)
            {
                if (completedExisting.Contains(entry.FileId))
                    continue;
                if (incoming.Files.TryGetValue(entry.FileId, out var saved) && saved.LocalPath is not null)
                {
                    var target = saved.LocalPath;
                    // A finished file that was removed from disk is fetched again to its old target.
                    if (saved.IsCompleted)
                        TryDeletePartial(target);
                    else if (File.Exists(target))
                    {
                        if (await HoldsEntryAsync(target, entry, incoming.Cancellation.Token).ConfigureAwait(false))
                        {
                            // Moved into place just before the app went away; only the mark is missing.
                            incoming.Files[entry.FileId] = new IncomingFileState(target, true);
                            if (_store is not null)
                                _ = QueueWrite($"record finished file {entry.FileId} of {offer.TransferId}",
                                    () => _store.UpdateFileAsync(offer.TransferId, entry.FileId, localPath: target,
                                        isCompleted: true, CancellationToken.None));
                            totalReceived += entry.SizeBytes;
                            savedPath = target;
                            completedExisting.Add(entry.FileId);
                            continue;
                        }
                        // Another file took the name while this transfer was paused. It is not ours to
                        // overwrite, so this one moves on under a free name, partial data included.
                        target = MoveAside(target);
                    }
                    var relative = RelativeTo(destination, target) ?? entry.RelativePath;
                    pending.Add((entry, relative, target));
                }
                else if (planned.TryGetValue(entry.FileId, out var item))
                {
                    pending.Add((entry, item.Relative, item.Target));
                }
            }
            foreach (var (entry, _, target) in pending)
            {
                incoming.Files[entry.FileId] = new IncomingFileState(target, false);
                targets[entry.FileId] = target;
            }
            if (_store is not null && targets.Count > 0)
            {
                // Saved for all files together before the first byte is requested, so after a crash, a
                // restart or on another day a folder still ends up in one place.
                await QueueWrite($"record the targets of {offer.TransferId}",
                    () => _store.SaveFileTargetsAsync(offer.TransferId, targets, CancellationToken.None))
                    .ConfigureAwait(false);
            }

            if (pending.Count == 0 && completedExisting.Count > 0)
            {
                Report(offer, offer.Title, totalReceived, "completed",
                    localPath: IsSingleFile(offer)
                        ? savedPath ?? destination
                        : FolderOfTargets(offer, incoming.Files, destination));
                return;
            }

            if (pending.Count == 0)
            {
                Report(offer, offer.Title, 0, "skipped");
                return;
            }

            foreach (var (entry, relative, target) in pending)
            {
                incoming.Cancellation.Token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var partial = target + ".part";

                var existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                if (existing > entry.SizeBytes)
                {
                    File.Delete(partial);
                    existing = 0;
                }

                Report(offer, relative, totalReceived, "downloading");
                totalReceived += await DownloadFileAsync(peer, offer, entry, partial, existing, totalReceived, incoming.Cancellation.Token)
                    .ConfigureAwait(false);

                var hash = await ComputeSha256Async(partial, incoming.Cancellation.Token).ConfigureAwait(false);
                if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(partial);
                    Report(offer, relative, totalReceived, "failed", "SHA-256 mismatch");
                    return;
                }

                File.Move(partial, target, overwrite: true);
                savedPath = target;
                incoming.Files[entry.FileId] = new IncomingFileState(target, true);
                // Queued behind the offer's save, so the file row cannot be updated before it exists.
                if (_store is not null)
                    _ = QueueWrite($"record finished file {entry.FileId} of {offer.TransferId}",
                        () => _store.UpdateFileAsync(offer.TransferId, entry.FileId, localPath: target,
                            isCompleted: true, CancellationToken.None));
                // One file of several is not the transfer finishing: only the last report below may
                // say "completed", or the sender closes the card and the receiver drops its tokens.
                Report(offer, relative, totalReceived, "downloading");
            }

            // One loose file is saved as that file, so the card reveals the file (with its conflict
            // renamed name); a folder or several files only have the folder to point at.
            Report(offer, offer.Title, offer.TotalBytes, "completed",
                localPath: IsSingleFile(offer) ? savedPath ?? destination : FolderOfTargets(offer, incoming.Files, destination));
        }
        catch (OperationCanceledException)
        {
            if (incoming.Paused)
                Report(offer, offer.Title, totalReceived, TransferStates.Failed, PausedText);
            else if (!_disposed)
                Report(offer, offer.Title, totalReceived, "cancelled");
        }
        catch (SourceFileProblemException problem)
        {
            // The sender says the file is gone or changed since the offer; both sides show one sentence,
            // naming the first affected file when the offer holds a folder or several files.
            var text = SourceFileProblems.Describe(problem.Problem, problem.RelativePath,
                severalFiles: !IsSingleFile(offer));
            Report(offer, offer.Title, totalReceived, TransferStates.Failed, text);
        }
        catch (TransferGoneException)
        {
            // The sender no longer has the offer (HTTP 404). Both sides show "No longer available"
            // and save it, and neither card ever shows the raw HTTP response.
            Report(offer, offer.Title, totalReceived, TransferStates.Gone);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Transfer {TransferId} failed", offer.TransferId);
            Report(offer, offer.Title, totalReceived, "failed", ex.Message);
        }
    }

    /// <summary>
    /// Works out where every entry of an offer is written. Loose files land directly in
    /// <c>&lt;sender&gt;/</c>; a sent folder keeps its own name. Existing names are never
    /// overwritten silently: the user decides (default: keep both).
    /// </summary>
    private async Task<List<(FileEntryDto Entry, string Relative)>> PlanLayoutAsync(
        FileOfferDto offer, string destination, CancellationToken ct, IReadOnlyList<FileEntryDto>? entries = null)
    {
        var files = entries ?? offer.Files;
        var plan = new List<(FileEntryDto Entry, string Relative)>();
        NameConflictDecision? appliedToAll = null;

        async Task<NameConflictDecision> AskAsync(string name, string full, bool isFolder)
        {
            if (appliedToAll is not null)
                return appliedToAll;
            var request = new NameConflictRequest(name, full, isFolder);
            NameConflictDecision decision;
            if (ConflictResolver is not null)
            {
                try
                {
                    decision = await ConflictResolver(request, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Name conflict resolver failed for {Path}", full);
                    decision = new NameConflictDecision(NameConflictAction.KeepBoth);
                }
            }
            else
            {
                decision = new NameConflictDecision(NameConflictAction.KeepBoth);
            }

            if (decision.ApplyToAll)
                appliedToAll = decision;
            return decision;
        }

        var segments = files.Select(f => RelativeSegments(f.RelativePath)).ToList();

        // A sent folder is one conflict, asked once, and keeps its own name unless renamed.
        var renamedRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var skippedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in segments.Where(s => s.Length > 1).Select(s => s[0]).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = SanitizeSegment(root);
            var full = Path.GetFullPath(Path.Combine(destination, name));
            if (!Directory.Exists(full) && !File.Exists(full))
            {
                renamedRoots[root] = name;
                continue;
            }
            if (HasPartialFile(full))
            {
                renamedRoots[root] = name;
                continue;
            }

            var decision = await AskAsync(name, full, isFolder: true).ConfigureAwait(false);
            switch (decision.Action)
            {
                case NameConflictAction.Replace:
                    DeleteExisting(full);
                    renamedRoots[root] = name;
                    break;
                case NameConflictAction.Skip:
                    skippedRoots.Add(root);
                    break;
                default:
                    renamedRoots[root] = UniqueName(destination, name, isFolder: true);
                    break;
            }
        }

        for (var i = 0; i < files.Count; i++)
        {
            var entry = files[i];
            var parts = segments[i];
            if (parts.Length == 0)
                continue;

            if (parts.Length > 1)
            {
                if (skippedRoots.Contains(parts[0]))
                    continue;
                plan.Add((entry, string.Join('/', new[] { renamedRoots[parts[0]] }.Concat(parts.Skip(1)))));
                continue;
            }

            var name = SanitizeSegment(parts[0]);
            var full = Path.GetFullPath(Path.Combine(destination, name));
            if (!File.Exists(full))
            {
                plan.Add((entry, name));
                continue;
            }
            if (File.Exists(full + ".part"))
            {
                plan.Add((entry, name));
                continue;
            }

            var decision = await AskAsync(name, full, isFolder: false).ConfigureAwait(false);
            switch (decision.Action)
            {
                case NameConflictAction.Replace:
                    File.Delete(full);
                    plan.Add((entry, name));
                    break;
                case NameConflictAction.Skip:
                    break;
                default:
                    plan.Add((entry, UniqueName(destination, name, isFolder: false)));
                    break;
            }
        }

        return plan;
    }

    private static string[] RelativeSegments(string relativePath) =>
        relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static string? FirstSavedTarget(FileOfferDto offer, Dictionary<string, IncomingFileState> files)
    {
        foreach (var entry in offer.Files)
        {
            if (files.TryGetValue(entry.FileId, out var saved) && saved.LocalPath is not null)
                return saved.LocalPath;
        }
        return null;
    }

    /// <summary>Recovers the receive folder from a saved target so a later-day restart keeps the layout.</summary>
    private static string TransferDestination(FileOfferDto offer, Dictionary<string, IncomingFileState> files,
        string savedTarget)
    {
        var entry = offer.Files.FirstOrDefault(f =>
            files.TryGetValue(f.FileId, out var saved) && saved.LocalPath == savedTarget) ?? offer.Files[0];
        var parts = RelativeSegments(entry.RelativePath);
        var dir = Path.GetDirectoryName(savedTarget) ?? savedTarget;
        if (parts.Length > 1)
        {
            for (var i = 0; i < parts.Length - 1; i++)
                dir = Path.GetDirectoryName(dir) ?? dir;
        }
        return dir;
    }

    private static string? RelativeTo(string destination, string target)
    {
        var relative = Path.GetRelativePath(destination, target);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
            return null;
        return relative.Replace('\\', '/');
    }

    private static string FolderOfTargets(FileOfferDto offer, Dictionary<string, IncomingFileState> files,
        string destination)
    {
        foreach (var entry in offer.Files)
        {
            if (!entry.RelativePath.Contains('/') && !entry.RelativePath.Contains('\\'))
                continue;
            if (!files.TryGetValue(entry.FileId, out var file) || file.LocalPath is null)
                continue;
            var parts = RelativeSegments(entry.RelativePath);
            var dir = Path.GetDirectoryName(file.LocalPath);
            for (var i = 0; i < parts.Length - 2 && dir is not null; i++)
                dir = Path.GetDirectoryName(dir);
            if (dir is not null)
                return dir;
        }
        return destination;
    }

    private async Task<bool> HoldsEntryAsync(string path, FileEntryDto entry, CancellationToken ct)
    {
        try
        {
            return new FileInfo(path).Length == entry.SizeBytes &&
                string.Equals(await ComputeSha256Async(path, ct).ConfigureAwait(false), entry.Sha256,
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A free name beside <paramref name="target"/>; the partial data received so far goes with it.</summary>
    private static string MoveAside(string target)
    {
        var folder = Path.GetDirectoryName(target)!;
        var free = Path.Combine(folder, UniqueName(folder, Path.GetFileName(target), isFolder: false));
        if (File.Exists(target + ".part"))
            File.Move(target + ".part", free + ".part", overwrite: true);
        return free;
    }

    private static void TryDeletePartial(string target)
    {
        try
        {
            if (File.Exists(target + ".part"))
                File.Delete(target + ".part");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool HasPartialFile(string folder) =>
        Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.part", SearchOption.AllDirectories).Any();

    private static void DeleteExisting(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else if (File.Exists(path))
            File.Delete(path);
    }

    /// <summary>
    /// Whether this process actually holds the transfer in memory (a live offer, or one put back at
    /// startup by <see cref="RestoreAsync"/>). Rows that are not held keep the AfterRestart mapping.
    /// </summary>
    public bool IsHeld(Guid transferId) => _outgoing.ContainsKey(transferId) || _incoming.ContainsKey(transferId);

    /// <summary>Finds <c>name (1).ext</c>, <c>name (2).ext</c>, ... in <paramref name="folder"/>.</summary>
    internal static string UniqueName(string folder, string name, bool isFolder)
    {
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isFolder ? string.Empty : Path.GetExtension(name);
        for (var i = 1; ; i++)
        {
            var candidate = $"{stem} ({i}){extension}";
            var full = Path.Combine(folder, candidate);
            // A ".part" file holds the name for a paused download that comes back to it.
            if (!File.Exists(full) && !Directory.Exists(full) && (isFolder || !File.Exists(full + ".part")))
                return candidate;
        }
    }

    private async Task<long> DownloadFileAsync(PeerInfo peer, FileOfferDto offer, FileEntryDto entry,
        string partial, long offset, long alreadyReceived, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            SecureConnector.UrlFor(peer.NodeId, $"/files/{offer.TransferId:N}/{Uri.EscapeDataString(entry.FileId)}"));
        request.Headers.Add(TokenHeader, entry.AccessToken);
        if (offset > 0)
            request.Headers.Range = new RangeHeaderValue(offset, null);

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // The clock is the injected one, so the timeout fires on the test clock instead of wall time.
            using var connectTimer = _options.TimeProvider.CreateTimer(_ => connectCts.Cancel(), null,
                _options.ConnectTimeout, Timeout.InfiniteTimeSpan);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
            connectTimer.Dispose();

            var append = response.StatusCode == HttpStatusCode.PartialContent && offset > 0;
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
                throw new IOException("Server rejected resume; delete the .part file to restart.");
            // A known reason travels in the header; without one the old handling (missing offer) applies.
            if (response.Headers.TryGetValues(SourceFileProblems.HeaderName, out var problemValues) &&
                SourceFileProblems.FromHeaderValue(problemValues.FirstOrDefault()) is { } problem)
                throw new SourceFileProblemException(problem, entry.RelativePath);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new TransferGoneException();
            response.EnsureSuccessStatusCode();

            var mode = append ? FileMode.Append : FileMode.Create;
            if (!append)
                offset = 0;

            var received = 0L;
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(partial, mode, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                var lastReport = _options.TimeProvider.GetUtcNow();
                // A sender that stops answering must fail the transfer instead of hanging it forever.
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                using var stallTimer = _options.TimeProvider.CreateTimer(_ => stall.Cancel(), null,
                    _options.TransferStallTimeout, Timeout.InfiniteTimeSpan);
                while (true)
                {
                    try
                    {
                        read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                    }
                    catch (IOException ex)
                    {
                        // Only the network read: an error while writing (disk full) keeps its own text.
                        throw new IOException(ConnectionLostText, ex);
                    }
                    if (read == 0)
                        break;
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    stallTimer.Change(_options.TransferStallTimeout, Timeout.InfiniteTimeSpan);
                    if (_options.TimeProvider.GetUtcNow() - lastReport > _options.ProgressInterval)
                    {
                        lastReport = _options.TimeProvider.GetUtcNow();
                        Report(offer, entry.RelativePath, alreadyReceived + offset + received, "downloading");
                    }
                }
            }

            var expected = entry.SizeBytes - offset;
            if (received != expected)
                throw new IOException($"Incomplete transfer: expected {expected} bytes, got {received}.");
            return offset + received;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Sender did not respond.");
        }
        catch (HttpRequestException ex) when (_localNetworkHint(ex) is { } hint)
        {
            // macOS Local Network permission missing: "No route to host" is a permission block, not a dead peer.
            throw new TimeoutException(hint);
        }
        catch (HttpRequestException ex) when (PeerRefusedException.In(ex) is { } refused)
        {
            throw refused;
        }
        catch (HttpRequestException ex) when (ex.InnerException is IOException)
        {
            throw new IOException(ConnectionLostText, ex);
        }
        catch (HttpRequestException ex) when (ex.InnerException is TimeoutException || ex.HttpRequestError == HttpRequestError.ConnectionError)
        {
            throw new TimeoutException("Sender did not respond.");
        }
    }

    private static bool IsSingleFile(FileOfferDto offer) =>
        offer.Files.Count == 1 &&
        !offer.Files[0].RelativePath.Contains('/') &&
        !offer.Files[0].RelativePath.Contains('\\');

    private static DateTimeOffset OfferExpiry(DateTimeOffset now, TimeSpan lifetime) =>
        lifetime <= TimeSpan.Zero ? DateTimeOffset.MaxValue : now + lifetime;

    private void Report(FileOfferDto offer, string fileName, long transferred, string state,
        string? error = null, string? localPath = null, bool notify = true)
    {
        // Shutdown keeps the last snapshot ("downloading") and stays silent for the download it
        // interrupted: it must not look like a receiver cancel to the sender.
        if (_disposed && _incoming.ContainsKey(offer.TransferId))
            return;
        // Cancels are final. Once a transfer reached "cancelled" (receiver) or "cancelledBySender",
        // no later "cancelled", "failed", "accepted" or progress update may overwrite it — e.g. a
        // download task reporting plain "cancelled" after the receiver explicitly cancelled, or a
        // stale status event arriving after the sender cancelled.
        if (_finalStates.TryGetValue(offer.TransferId, out var finalState) && finalState != state)
        {
            // Exceptions where the sender's cancel wins over something that raced it: the receiver
            // cancelling their own download and the receiver declining the offer. Nothing may be
            // resumed or accepted after it, and both sides keep the same label.
            var senderWins = (state == "cancelledBySender" && finalState is "cancelled" or "declined")
                || (state == "cancelled" && finalState is "declined" or "cancelledByReceiver");
            if (!senderWins)
            {
                _log?.LogInformation("Transfer {TransferId}: ignoring late '{State}' report; already '{Final}'.",
                    offer.TransferId, state, finalState);
                return;
            }
        }
        if (state is "cancelled" or "cancelledBySender" or "expired" or "gone")
            _finalStates[offer.TransferId] = state;

        var isIncoming = _incoming.ContainsKey(offer.TransferId);
        _outgoing.TryGetValue(offer.TransferId, out var outgoing);
        ProgressChanged?.Invoke(this, new TransferProgress
        {
            TransferId = offer.TransferId,
            PeerName = offer.FromName,
            PeerNodeId = isIncoming ? offer.FromNodeId : outgoing?.PeerNodeId ?? "",
            IsIncoming = isIncoming,
            FileName = fileName,
            BytesTransferred = transferred,
            TotalBytes = offer.TotalBytes,
            State = state,
            Error = error,
            LocalPath = localPath,
            CreatedUtc = offer.CreatedUtc
        });
        if (_store is not null)
        {
            _incoming.TryGetValue(offer.TransferId, out var incoming);
            if (outgoing is not null || incoming is not null)
                PersistSnapshot(offer, isIncoming, transferred, state, error, localPath);
            // Once the files can no longer be downloaded, the tokens are worthless: drop them so the
            // database never keeps a valid download permission for a closed transfer. A receiver
            // cancel ("cancelled") is deliberately absent — the receiver may still resume. The write
            // goes through the same ordered queue as the snapshot, so it can never run before the
            // offer row exists or be lost on exit.
            if (state is "completed" or "declined" or "skipped" or TransferStates.Expired or TransferStates.Gone
                or "cancelledBySender")
                QueueWrite($"clear the access tokens of {offer.TransferId}",
                    () => _store!.ClearAccessTokensAsync(offer.TransferId, CancellationToken.None));
        }
        if (isIncoming && _incoming.TryGetValue(offer.TransferId, out var tracked))
        {
            tracked.CurrentState = state;
            tracked.CurrentError = error;
            tracked.CurrentBytes = transferred;
        }
        if (notify)
            NotifySender(offer, fileName, transferred, state, error);
    }

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value) =>
        DateTimeOffset.FromUnixTimeMilliseconds(value.ToUnixTimeMilliseconds());

    /// <summary>Keeps the transfer row in SQLite in step with the live progress, for the timeline after a restart.</summary>
    private void PersistSnapshot(FileOfferDto offer, bool isIncoming, long transferred, string state,
        string? error, string? localPath)
    {
        string peerNodeId;
        string peerName;
        if (isIncoming)
        {
            peerNodeId = offer.FromNodeId;
            peerName = offer.FromName;
        }
        else
        {
            var outgoing = _outgoing.TryGetValue(offer.TransferId, out var o) ? o : null;
            if (outgoing is null)
                return;
            peerNodeId = outgoing.PeerNodeId;
            peerName = _peers.Find(peerNodeId)?.UserName ?? offer.FromName;
        }
        var entry = new TransferRecord
        {
            Id = offer.TransferId,
            LocalNodeId = _identity.NodeId,
            PeerNodeId = peerNodeId,
            PeerName = peerName,
            Title = offer.Title,
            State = state,
            Error = error,
            SavedPath = localPath,
            BytesTransferred = transferred,
            TotalBytes = offer.TotalBytes,
            IsIncoming = isIncoming,
            TimestampUnixMs = (offer.CreatedUtc ?? _options.TimeProvider.GetUtcNow()).ToUnixTimeMilliseconds(),
            OfferExpiresUnixMs = offer.ExpiresUtc.ToUnixTimeMilliseconds(),
            OfferLifetimeSeconds = offer.LifetimeSeconds ?? (_options.OfferLifetime <= TimeSpan.Zero
                ? 0
                : (long)_options.OfferLifetime.TotalSeconds)
        };
        if (isIncoming && _incoming.TryGetValue(offer.TransferId, out var incomingRow))
            entry.ReceiveFolder = incomingRow.DestinationRoot;
        // The file rows are written once, with the offer. Later progress snapshots carry none, so
        // they cannot clobber the local paths and completion flags collected while downloading.
        if (state is "offered" or TransferStates.Undelivered)
        {
            var outgoingFiles = _outgoing.TryGetValue(offer.TransferId, out var o) ? o?.Files : null;
            if (outgoingFiles is not null)
            {
                // Sender: keep the source path and the write time of each file, so a restart can
                // serve and re-check them without hashing anything again.
                for (var i = 0; i < offer.Files.Count && i < outgoingFiles.Count; i++)
                {
                    var served = outgoingFiles[i];
                    entry.Files.Add(new TransferFileRecord
                    {
                        Id = Guid.NewGuid(),
                        FileId = served.FileId,
                        Position = i,
                        RelativePath = served.RelativePath,
                        SizeBytes = served.Size,
                        Sha256 = served.Sha256,
                        AccessToken = served.Token,
                        LocalPath = served.FullPath,
                        LastWriteUnixMs = new DateTimeOffset(served.LastWriteTicks, TimeSpan.Zero)
                            .ToUnixTimeMilliseconds()
                    });
                }
            }
            else
            {
                // Receiver: the offer as it arrived; the local path is filled in per finished file.
                for (var i = 0; i < offer.Files.Count; i++)
                {
                    var dto = offer.Files[i];
                    entry.Files.Add(new TransferFileRecord
                    {
                        Id = Guid.NewGuid(),
                        FileId = dto.FileId,
                        Position = i,
                        RelativePath = dto.RelativePath,
                        SizeBytes = dto.SizeBytes,
                        Sha256 = dto.Sha256,
                        AccessToken = dto.AccessToken
                    });
                }
            }
        }
        var seq = Interlocked.Increment(ref _persistCounter);
        QueueWrite($"persist transfer {entry.Id}", () => SaveSnapshotAsync(entry, seq));
    }

    /// <summary>
    /// Writes that must not overtake an earlier one run here, one at a time and in the order they
    /// were queued: the offer's own save comes first, so a token or file update can never reach the
    /// database before the row it belongs to. A failed write is logged instead of vanishing, and
    /// <see cref="DisposeAsync"/> waits for the tail so a quit does not drop a finished write.
    /// </summary>
    private Task QueueWrite(string description, Func<Task> write)
    {
        Task previous;
        lock (_writeLock)
        {
            previous = _writeTail;
            // Task.Run keeps the write off the calling thread: a lock here must only chain the
            // next task, never run database work synchronously inside it.
            _writeTail = Task.Run(() => ContinueAfterAsync(previous, description, write));
            return _writeTail;
        }
    }

    /// <summary>
    /// Runs a change that first reads the saved row and then decides. It waits behind the writes that
    /// are already queued: read earlier, the row would still say "offered" right after our own cancel,
    /// and a late "downloading" would replace "cancelled" for good. The sequence number is taken now,
    /// so a snapshot queued later still wins.
    /// </summary>
    private Task ChangeSavedRowAsync(string description, Func<long, Task> change)
    {
        var seq = Interlocked.Increment(ref _persistCounter);
        return QueueWrite(description, () => change(seq));
    }

    private async Task ContinueAfterAsync(Task previous, string description, Func<Task> write)
    {
        await previous.ConfigureAwait(false);
        try
        {
            await write().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to {Description}", description);
        }
    }

    /// <summary>
    /// Saves run one at a time and an older snapshot never overwrites a newer one: the offer is
    /// persisted when it arrives, so parallel fire-and-forget writes used to be able to leave the
    /// row at "offered" after a cancel had already been reported.
    /// </summary>
    private async Task SaveSnapshotAsync(TransferRecord entry, long seq)
    {
        await _persistGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_persistSeq.TryGetValue(entry.Id, out var written) && written > seq)
                return;
            _persistSeq[entry.Id] = seq;
            await _store!.SaveAsync(entry, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist transfer {TransferId}", entry.Id);
        }
        finally
        {
            _persistGate.Release();
        }
    }

    /// <summary>
    /// Marks the saved card of an offer that is no longer in memory as "No longer available". Only a
    /// card that could still look live is touched; a finished card keeps the state it ended in.
    /// </summary>
    private Task MarkStoredGoneAsync(Guid transferId) =>
        ChangeSavedRowAsync($"mark transfer {transferId} as no longer available",
            seq => MarkStoredGoneAsync(transferId, seq));

    private async Task MarkStoredGoneAsync(Guid transferId, long seq)
    {
        if (_store is null)
            return;
        try
        {
            var record = await _store.GetAsync(transferId).ConfigureAwait(false);
            if (record is null || record.State is TransferStates.Completed or TransferStates.Declined
                or TransferStates.Skipped or TransferStates.Cancelled or TransferStates.CancelledByReceiver
                or TransferStates.CancelledBySender or TransferStates.Expired or TransferStates.Gone)
                return;

            record.State = TransferStates.Gone;
            record.Error = null;
            await SaveSnapshotAsync(record, seq).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to mark transfer {TransferId} as no longer available", transferId);
        }
    }

    /// <summary>
    /// Applies a receiver status to a saved card whose offer is no longer in memory, and tells the open
    /// timeline about it. The card must be our own outgoing one for the peer that reported the status,
    /// so a report can never move another peer's card.
    /// </summary>
    private Task UpdateStoredFromStatusAsync(TransferStatus status) =>
        ChangeSavedRowAsync($"update transfer {status.TransferId} from a status",
            seq => UpdateStoredFromStatusAsync(status, seq));

    private async Task UpdateStoredFromStatusAsync(TransferStatus status, long seq)
    {
        if (_store is null)
            return;

        var state = status.State == "cancelled" ? "cancelledByReceiver" : status.State;
        if (state is not ("downloading" or "completed" or "failed" or "declined" or "skipped"
            or "cancelledByReceiver" or "gone" or "expired"))
            return;

        try
        {
            var record = await _store.GetAsync(status.TransferId).ConfigureAwait(false);
            if (record is null || record.IsIncoming || record.PeerNodeId != status.FromNodeId)
                return;
            // A card that already ended for good keeps its label: the receiver's "cancelled" can arrive
            // after our own cancel dropped the offer, and must not rewrite who cancelled.
            if (record.State is TransferStates.Completed or TransferStates.Declined or TransferStates.Cancelled)
                return;

            var error = state == "cancelledByReceiver" && status.Error is null
                ? "Cancelled by the receiver"
                : status.Error;
            if (record.State == state && record.Error == error)
                return;

            record.State = state;
            record.Error = error;
            record.BytesTransferred = Math.Max(record.BytesTransferred, status.BytesTransferred);
            await SaveSnapshotAsync(record, seq).ConfigureAwait(false);

            ProgressChanged?.Invoke(this, new TransferProgress
            {
                TransferId = record.Id,
                PeerName = record.PeerName,
                PeerNodeId = record.PeerNodeId,
                IsIncoming = false,
                FileName = status.FileName,
                BytesTransferred = record.BytesTransferred,
                TotalBytes = record.TotalBytes,
                State = state,
                Error = error,
                CreatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(record.TimestampUnixMs)
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update stored transfer {TransferId} from a status", status.TransferId);
        }
    }

    /// <summary>Tells the offering side what the receiver did with the transfer.</summary>
    private void NotifySender(FileOfferDto offer, string fileName, long transferred, string state, string? error)
    {
        if (!_incoming.ContainsKey(offer.TransferId))
            return;
        var peer = _peers.Find(offer.FromNodeId);
        if (peer is null)
            return;

        if (state == "downloading")
        {
            var now = _options.TimeProvider.GetUtcNow();
            if (_lastStatusSent.TryGetValue(offer.TransferId, out var last) &&
                now - last < TimeSpan.FromMilliseconds(400))
            {
                return;
            }
            _lastStatusSent[offer.TransferId] = now;
        }

        var status = new TransferStatus
        {
            TransferId = offer.TransferId,
            FromNodeId = _identity.NodeId,
            State = state,
            FileName = fileName,
            BytesTransferred = transferred,
            TotalBytes = offer.TotalBytes,
            Error = error
        };

        SendStatus(peer, status);
    }

    private void SendStatus(PeerInfo peer, TransferStatus status)
    {
        lock (_statusLock)
        {
            var previous = _statusTails.GetValueOrDefault(peer.NodeId, Task.CompletedTask);
            _statusTails[peer.NodeId] = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    var connection = await _connections.GetAsync(peer, _cts.Token).ConfigureAwait(false);
                    await connection.InvokeAsync("ReportTransferStatus", [status], _cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not send status {State} of transfer {TransferId} to {Peer}",
                        status.State, status.TransferId, peer.UserName);
                }
                finally
                {
                    if (status.State is "completed" or "failed" or "cancelled" or "cancelledBySender" or "skipped" or "declined")
                        _lastStatusSent.TryRemove(status.TransferId, out _);
                }
            });
        }
    }

    /// <summary>The sender of a transfer we were offered (or were receiving) cancelled it.</summary>
    private void OnTransferCancelledBySender(object? sender, (Guid TransferId, string FromNodeId) args)
    {
        if (_incoming.TryGetValue(args.TransferId, out var incoming) &&
            incoming.Offer.FromNodeId == args.FromNodeId)
        {
            // A cancel that was sent late, after the files had arrived: they are here, so the card
            // stays "Completed".
            if (incoming.CurrentState == TransferStates.Completed)
                return;
            incoming.Cancellation.Cancel();
            // The sender cancelled and knows it. Reported back, "Cancelled by the sender" reached the sender's
            // own card before its "Cancelled by you" and stayed there.
            Report(incoming.Offer, incoming.Offer.Title, 0, "cancelledBySender", "Cancelled by the sender",
                notify: false);
            // A cancel is final: drop the live offer too, so a late Decline/Accept finds nothing and
            // can never overwrite the card with "declined".
            _incoming.TryRemove(args.TransferId, out _);
            _ = DeletePartialsAsync(incoming);
            return;
        }

        // No live offer: the receiver already declined it, and the sender's cancel won the race.
        // Rewrite the saved row and the card so both read "Cancelled by the sender" as well.
        _ = ApplyLateSenderCancelAsync(args.TransferId, args.FromNodeId);
    }

    /// <summary>
    /// Removes the ".part" files of a transfer that nobody can resume any more. Finished files of a
    /// folder stay. After the receiver's own cancel the partial data is kept: that one can be resumed.
    /// </summary>
    private async Task DeletePartialsAsync(IncomingTransfer incoming)
    {
        try
        {
            // The download holds its file open until it has stopped.
            if (incoming.Task is { } download)
                await download.ConfigureAwait(false);
            var targets = incoming.Files.Values.Where(f => !f.IsCompleted).Select(f => f.LocalPath).ToList();
            // Not touched since a restart: where it was saved is only in the database.
            if (incoming.Files.Count == 0 && _store is not null &&
                await _store.GetAsync(incoming.Offer.TransferId, CancellationToken.None).ConfigureAwait(false) is { } stored)
                targets.AddRange(stored.Files.Where(f => !f.IsCompleted).Select(f => f.LocalPath));
            foreach (var target in targets.OfType<string>())
                TryDeletePartial(target);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not remove the partial files of {TransferId}", incoming.Offer.TransferId);
        }
    }

    private Task ApplyLateSenderCancelAsync(Guid transferId, string fromNodeId) =>
        ChangeSavedRowAsync($"mark transfer {transferId} as cancelled by the sender",
            seq => ApplyLateSenderCancelAsync(transferId, fromNodeId, seq));

    private async Task ApplyLateSenderCancelAsync(Guid transferId, string fromNodeId, long seq)
    {
        if (_store is null || _disposed)
            return;
        try
        {
            var rows = await _store.GetForPeerAsync(fromNodeId, ct: CancellationToken.None).ConfigureAwait(false);
            var row = rows.FirstOrDefault(r =>
                r.Id == transferId && r.IsIncoming && r.State is "offered" or "declined");
            if (row is null)
                return;
            row.State = "cancelledBySender";
            row.Error = "Cancelled by the sender";
            await SaveSnapshotAsync(row, seq).ConfigureAwait(false);
            ProgressChanged?.Invoke(this, new TransferProgress
            {
                TransferId = transferId,
                PeerName = row.PeerName,
                PeerNodeId = fromNodeId,
                IsIncoming = true,
                FileName = row.Title,
                BytesTransferred = row.BytesTransferred,
                TotalBytes = row.TotalBytes,
                State = "cancelledBySender",
                Error = "Cancelled by the sender",
                CreatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(row.TimestampUnixMs)
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to mark transfer {TransferId} as cancelled by the sender", transferId);
        }
    }

    private void OnTransferStatus(object? sender, TransferStatus status)
    {
        // Only an echo of our own cancel, from a peer that still sends it.
        if (status.State == TransferStates.CancelledBySender)
            return;
        if (!_outgoing.TryGetValue(status.TransferId, out var transfer))
        {
            // The offer can be gone from memory here (expired, or this is a late report) while the
            // card is still on screen. A saved card still follows the receiver's report, but only
            // when it is our own outgoing card for the peer that reported it.
            _ = UpdateStoredFromStatusAsync(status);
            return;
        }
        if (transfer.PeerNodeId != status.FromNodeId)
            return;

        // The receiver's cancel arrives as "cancelled"; on the sender's card it reads
        // "Cancelled by the receiver". Like every final state it is saved, so a reload shows
        // the same label, and a final already reported (e.g. the sender cancelled first) wins.
        var state = status.State == "cancelled" ? "cancelledByReceiver" : status.State;
        var error = state == "cancelledByReceiver" && status.Error is null
            ? "Cancelled by the receiver"
            : status.Error;
        if (_finalStates.TryGetValue(status.TransferId, out var finalState) && finalState != state)
        {
            // A receiver who cancelled their own download or whose download failed can resume it, so
            // "downloading" after "cancelledByReceiver" or "failed" is a resume and lifts the final
            // mark; the sender then follows the transfer to "Completed", also when it was away
            // during the resume and only hears the end. Every other late status (the receiver's
            // cancel, a decline, progress) still cannot overwrite it.
            if (finalState is "cancelledByReceiver" or "failed" && state is "downloading" or "completed")
                _finalStates.TryRemove(status.TransferId, out _);
            else
            {
                _log?.LogInformation("Transfer {TransferId}: ignoring late '{State}' status; already '{Final}'.",
                    status.TransferId, state, finalState);
                return;
            }
        }
        var isFinal = state is "cancelledByReceiver" or "declined" or "completed" or "failed" or "skipped"
            or "gone" or "expired";
        if (isFinal)
            _finalStates[status.TransferId] = state;
        // The answer itself may have been missed; a report about the download or the decline proves it.
        if (state is "downloading" or "completed" or "failed" or "cancelledByReceiver")
            transfer.Accepted = true;
        else if (state == "declined")
            transfer.Declined = true;

        var peerName = _peers.Find(status.FromNodeId)?.UserName ?? "Peer";
        ProgressChanged?.Invoke(this, new TransferProgress
        {
            TransferId = status.TransferId,
            PeerName = peerName,
            PeerNodeId = transfer.PeerNodeId,
            IsIncoming = false,
            FileName = status.FileName,
            BytesTransferred = status.State == "completed" ? transfer.Offer.TotalBytes : status.BytesTransferred,
            TotalBytes = transfer.Offer.TotalBytes,
            State = state,
            Error = error,
            CreatedUtc = transfer.Offer.CreatedUtc
        });

        if (isFinal)
        {
            PersistSnapshot(transfer.Offer, isIncoming: false, status.BytesTransferred, state, error, localPath: null);
            // This report does not go through Report, so the sender's own tokens are cleared here:
            // once the receiver has the files, or gave up on them, the download permission is dead.
            // A receiver cancel ("cancelledByReceiver") is left out so that a resume still works.
            if (state is "completed" or "declined" or "skipped" or TransferStates.Expired or TransferStates.Gone)
                QueueWrite($"clear the access tokens of {status.TransferId}",
                    () => _store?.ClearAccessTokensAsync(status.TransferId, CancellationToken.None)
                        ?? Task.CompletedTask);
        }
    }

    public async Task ServeFileAsync(HttpContext context, Guid transferId, string fileId)
    {
        if (!_outgoing.TryGetValue(transferId, out var transfer) ||
            (!transfer.Accepted && transfer.ExpiresUtc < _options.TimeProvider.GetUtcNow()))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // The offer belongs to one peer, and the connection says who is asking.
        if (context.Features.Get<ConnectedPeer>()?.NodeId != transfer.PeerNodeId)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var token = context.Request.Headers[TokenHeader].ToString();
        var file = transfer.Files.FirstOrDefault(f => f.FileId == fileId);
        if (file is null || !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(file.Token), System.Text.Encoding.UTF8.GetBytes(token)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        FileStream stream;
        try
        {
            stream = OpenSource(transfer, file);
        }
        catch (SourceFileProblemException problem)
        {
            var text = SourceFileProblems.Describe(problem.Problem, problem.RelativePath,
                severalFiles: !IsSingleFile(transfer.Offer));
            // The sender's own card says the same thing at once; the receiver reports it as well below.
            Report(transfer.Offer, file.RelativePath, 0, TransferStates.Failed, text);
            context.Response.StatusCode = problem.Problem == SourceFileProblem.Deleted
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status409Conflict;
            context.Response.Headers[SourceFileProblems.HeaderName] =
                SourceFileProblems.ToHeaderValue(problem.Problem);
            return;
        }

        await using var _ = stream;
        var length = stream.Length;
        var start = 0L;
        var end = length - 1;

        context.Response.Headers.AcceptRanges = "bytes";
        context.Response.ContentType = "application/octet-stream";
        context.Response.Headers.ContentDisposition =
            $"attachment; filename*=UTF-8''{Uri.EscapeDataString(Path.GetFileName(file.RelativePath))}";

        if (context.Request.Headers.Range.Count > 0 &&
            RangeHeaderValue.TryParse(context.Request.Headers.Range, out var range) &&
            range.Ranges.Count == 1)
        {
            var requested = range.Ranges.First();
            start = requested.From ?? 0;
            if (requested.To is { } to)
                end = Math.Min(to, length - 1);
            if (start >= length)
            {
                context.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                context.Response.Headers.ContentRange = $"bytes */{length}";
                return;
            }
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange = $"bytes {start}-{end}/{length}";
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
        }

        context.Response.ContentLength = end - start + 1;
        stream.Seek(start, SeekOrigin.Begin);
        var remaining = end - start + 1;
        var buffer = new byte[81920];
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), context.RequestAborted).ConfigureAwait(false);
            if (read == 0)
                break;
            await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted).ConfigureAwait(false);
            remaining -= read;
        }
    }

    /// <summary>
    /// Opens an offered file only while it still matches the size and write time recorded with the offer.
    /// A missing or edited file becomes a <see cref="SourceFileProblemException"/>; the sender's local path
    /// never leaves the process.
    /// </summary>
    private static FileStream OpenSource(OutgoingTransfer transfer, ServedFile file)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new SourceFileProblemException(SourceFileProblem.Deleted, file.RelativePath);
        }

        var info = new FileInfo(file.FullPath);
        if (info.Length == file.Size && TruncateToSeconds(info.LastWriteTimeUtc) == file.LastWriteTicks)
            return stream;
        stream.Dispose();
        throw new SourceFileProblemException(SourceFileProblem.Changed, file.RelativePath);
    }

    /// <summary>
    /// Whole seconds: NTFS, APFS and FAT agree on this and disagree below it, so both the offer and the
    /// check use it and an untouched file is never called changed.
    /// </summary>
    private static long TruncateToSeconds(DateTime utc) =>
        utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond;

    /// <summary>
    /// The database column says Unix milliseconds, so it gets Unix milliseconds: the whole-second
    /// write time saved with an offer converts back to the ticks the source check compares against.
    /// </summary>
    private static long UnixMsToTicks(long unixMs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcTicks;

    private static IEnumerable<(string FullPath, string RelativePath)> Expand(string path)
    {
        if (File.Exists(path))
        {
            yield return (path, Path.GetFileName(path));
            yield break;
        }
        if (!Directory.Exists(path))
            yield break;

        var root = Path.TrimEndingDirectorySeparator(path);
        var baseName = Path.GetFileName(root);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                continue;
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            yield return (file, $"{baseName}/{relative}");
        }
    }

    public static string SanitizeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "unknown";
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        var cleaned = new string(value.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "unknown" : cleaned;
    }

    public static string SafeCombine(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Absolute paths are not allowed.");

        var rawSegments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Any(s => s is "." or ".."))
            throw new InvalidDataException("Path escapes the download directory.");

        var segments = rawSegments.Select(SanitizeSegment).ToArray();
        if (segments.Length == 0)
            throw new InvalidDataException("Empty file path in offer.");
        var full = Path.GetFullPath(Path.Combine(root, Path.Combine(segments)));
        var normalizedRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(normalizedRoot, StringComparison.Ordinal))
            throw new InvalidDataException("Path escapes the download directory.");
        return full;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Puts the open offers of the last run back into memory before the hub starts, so an answer or a
    /// download request can never arrive too early. Files are never hashed again: the size, SHA-256
    /// and write time saved with the offer are trusted, and the sender re-checks them at download time.
    /// A row that cannot be restored (written by v1.0.0, or without its file rows) is left exactly as
    /// <see cref="TransferStates.AfterRestart"/> shows it, with no action button.
    /// </summary>
    public async Task RestoreAsync(ITransferStore store, CancellationToken ct = default)
    {
        if (_store is null)
            return;
        var records = await store.GetOpenOffersAsync(ct).ConfigureAwait(false);
        var now = _options.TimeProvider.GetUtcNow();
        foreach (var record in records)
        {
            if (record.Files.Count == 0 || record.OfferExpiresUnixMs is not { } expiresMs)
                continue; // not restorable: v1.0.0 row or without file rows — keeps AfterRestart's card

            var offer = new FileOfferDto
            {
                TransferId = record.Id,
                FromNodeId = record.IsIncoming ? record.PeerNodeId : _identity.NodeId,
                FromName = record.PeerName,
                Title = record.Title,
                TotalBytes = record.TotalBytes,
                ExpiresUtc = record.OfferLifetimeSeconds == 0
                    ? DateTimeOffset.MaxValue
                    : DateTimeOffset.FromUnixTimeMilliseconds(expiresMs),
                LifetimeSeconds = record.OfferLifetimeSeconds,
                CreatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(record.TimestampUnixMs),
                Files = record.Files
                    .OrderBy(f => f.Position)
                    .Select(f => new FileEntryDto(f.FileId, f.RelativePath, f.SizeBytes, f.Sha256, f.AccessToken ?? ""))
                    .ToList()
            };

            var expired = offer.ExpiresUtc < now;
            if (record.IsIncoming)
            {
                // The lifetime ran out while the app was closed: an offer nobody answered expires,
                // the same as it would have if the app had stayed up. Nothing is extended by the
                // restart.
                if (expired && record.State == "offered")
                {
                    await store.SaveAsync(new TransferRecord
                    {
                        Id = record.Id, LocalNodeId = record.LocalNodeId, PeerNodeId = record.PeerNodeId,
                        PeerName = record.PeerName, Title = record.Title, State = TransferStates.Expired,
                        SavedPath = record.SavedPath, BytesTransferred = record.BytesTransferred,
                        TotalBytes = record.TotalBytes, IsIncoming = true, TimestampUnixMs = record.TimestampUnixMs
                    }, ct).ConfigureAwait(false);
                    await store.ClearAccessTokensAsync(record.Id, ct).ConfigureAwait(false);
                    continue;
                }
                // A card that already failed or was cancelled keeps its label. Past its lifetime
                // there is nothing left to resume, so its tokens are worthless and it stays out of
                // memory instead of sitting there forever.
                if (expired && record.State is TransferStates.Failed or "cancelled")
                {
                    await store.ClearAccessTokensAsync(record.Id, ct).ConfigureAwait(false);
                    continue;
                }
                var incoming = new IncomingTransfer
                {
                    Offer = offer,
                    DestinationRoot = record.ReceiveFolder ?? _options.DownloadDirectory,
                    Answered = record.State != "offered",
                    CurrentState = record.State,
                    CurrentError = record.Error,
                    CurrentBytes = record.BytesTransferred
                };
                foreach (var file in record.Files)
                    incoming.Files[file.FileId] = new IncomingFileState(file.LocalPath, file.IsCompleted);
                if (!_incoming.TryAdd(record.Id, incoming))
                    continue;
                // The download was already under way (or agreed) when the app closed: the card
                // becomes "failed — interrupted" with Resume, the same as a lost connection.
                if (record.State is "accepted" or "downloading")
                {
                    Report(offer, offer.Title, record.BytesTransferred, TransferStates.Failed,
                        "Interrupted by a restart", notify: false);
                    _finalStates[record.Id] = TransferStates.Failed;
                }
                else if (record.State is TransferStates.Failed or "cancelled")
                {
                    // Failed and self-cancelled keep Resume: the final state must not block it.
                    _finalStates.TryRemove(record.Id, out _);
                }
            }
            else if (record.State == TransferStates.Cancelled)
            {
                // Only a cancel the peer has not heard of still has its tokens.
                if (record.Files.All(f => f.AccessToken is null))
                    continue;
                if (expired)
                    await store.ClearAccessTokensAsync(record.Id, ct).ConfigureAwait(false);
                else
                    _pendingCancels[record.Id] = new PendingCancel(record.PeerNodeId, offer, offer.ExpiresUtc);
            }
            else
            {
                // An unanswered offer must be expired here and now, not when the minute-long loop
                // first ticks; and a failed or receiver-cancelled offer past its lifetime can no
                // longer be resumed, so it is not restored (its row keeps its label).
                if (expired && record.State != TransferStates.Undelivered)
                {
                    if (record.State == "offered")
                    {
                        await store.SaveAsync(new TransferRecord
                        {
                            Id = record.Id, LocalNodeId = record.LocalNodeId, PeerNodeId = record.PeerNodeId,
                            PeerName = record.PeerName, Title = record.Title, State = TransferStates.Expired,
                            SavedPath = record.SavedPath, BytesTransferred = record.BytesTransferred,
                            TotalBytes = record.TotalBytes, IsIncoming = false, TimestampUnixMs = record.TimestampUnixMs
                        }, ct).ConfigureAwait(false);
                    }
                    if (record.State is "offered" or TransferStates.Failed or "cancelledByReceiver")
                    {
                        await store.ClearAccessTokensAsync(record.Id, ct).ConfigureAwait(false);
                        continue;
                    }
                }
                var files = record.Files.OrderBy(f => f.Position).Select(f => new ServedFile(
                    f.FileId, f.LocalPath ?? "", f.RelativePath, f.SizeBytes,
                    UnixMsToTicks(f.LastWriteUnixMs ?? 0), f.Sha256, f.AccessToken ?? "")).ToList();
                var outgoing = new OutgoingTransfer
                {
                    TransferId = record.Id,
                    PeerNodeId = record.PeerNodeId,
                    Offer = offer,
                    Files = files,
                    ExpiresUtc = offer.ExpiresUtc,
                    // "accepted" (and the states after it) count as answered, so the transfer is
                    // still served after its lifetime; only an unanswered offer expires.
                    Accepted = record.State is not ("offered" or TransferStates.Undelivered),
                    Declined = record.State == "declined",
                    Undelivered = record.State == TransferStates.Undelivered
                };
                if (!_outgoing.TryAdd(record.Id, outgoing))
                    continue;
                // Re-report from the saved data so the card shows again; no state change, no hashing.
                Report(offer, offer.Title, record.BytesTransferred, record.State, record.Error,
                    localPath: record.SavedPath, notify: false);
            }
        }
        // The cards are read from the database as soon as the app starts, so the states set here must
        // be in it by then: an interrupted download would otherwise still read "Downloading".
        Task pending;
        lock (_writeLock)
            pending = _writeTail;
        await pending.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task ExpiryLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), _options.TimeProvider);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            var now = _options.TimeProvider.GetUtcNow();
            foreach (var (id, transfer) in _outgoing)
            {
                if (transfer.ExpiresUtc >= now)
                    continue;
                // The lifetime is for answering. A transfer the receiver accepted runs to its end, however
                // long it takes; until then the offer stays, so it can still be served and cancelled.
                if (transfer.Undelivered)
                    continue;
                if (transfer.Accepted && !_finalStates.ContainsKey(id))
                    continue;
                // An unanswered offer expires on both sides: each side reports it here from its own
                // clock, saves the card and offers no action, then drops the offer. The receiver
                // runs the same check, so neither side has to tell the other. An answered one keeps
                // the state it ended in ("Declined", "Completed") and is only dropped.
                if (!transfer.Accepted && !transfer.Declined)
                    Report(transfer.Offer, transfer.Offer.Title, 0, TransferStates.Expired, notify: false);
                _outgoing.TryRemove(id, out _);
            }
            foreach (var id in _pendingCancels.Keys.ToList())
            {
                if (_pendingCancels.TryGetValue(id, out var pending) && pending.ExpiresUtc < now)
                    _pendingCancels.TryRemove(id, out _);
            }
            foreach (var (id, transfer) in _incoming)
            {
                // Only an offer nobody answered may expire. An answered card — accepted, resumed, or
                // restored from an earlier run as failed or cancelled — keeps its own state.
                if (transfer.Offer.ExpiresUtc >= now || transfer.Task is not null || transfer.Answered)
                    continue;
                Report(transfer.Offer, transfer.Offer.Title, 0, TransferStates.Expired, notify: false);
                _incoming.TryRemove(id, out _);
            }
        }
    }

    private bool _disposed;

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_expiryLoop is not null)
        {
            try { await _expiryLoop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        foreach (var transfer in _incoming.Values)
        {
            transfer.Cancellation.Cancel();
            transfer.Cancellation.Dispose();
        }
        // Give the pending writes a moment to finish. They run one at a time through the queue, so
        // waiting for its tail means every queued snapshot, token clear and file update reached the
        // database before it closes. A write enqueued while we wait extends the tail, so it is
        // sampled again until it stops moving — all inside the same limit, and the gate the direct
        // snapshot calls use is drained too.
        if (_store is not null)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                while (true)
                {
                    Task tail;
                    lock (_writeLock)
                        tail = _writeTail;
                    await tail.WaitAsync(limit.Token).ConfigureAwait(false);
                    await _persistGate.WaitAsync(limit.Token).ConfigureAwait(false);
                    _persistGate.Release();
                    lock (_writeLock)
                    {
                        if (ReferenceEquals(tail, _writeTail))
                            break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }
        _http.Dispose();
        _events.FileOfferReceived -= OnOfferReceived;
        _events.FileOfferAnswered -= OnOfferAnswered;
        _events.TransferStatusReceived -= OnTransferStatus;
        _peers.Changed -= OnPeerChanged;
        _cts.Dispose();
    }
}

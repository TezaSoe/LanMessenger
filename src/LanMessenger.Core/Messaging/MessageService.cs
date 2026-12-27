using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;
using LanMessenger.Core.Storage;

namespace LanMessenger.Core.Messaging;

/// <summary>
/// Owns the message lifecycle: persistence, delivery attempts, acknowledgements,
/// read receipts and retrying messages for peers that were offline.
/// </summary>
public sealed class MessageService : IAsyncDisposable
{
    private readonly NodeIdentity _identity;
    private readonly MessengerOptions _options;
    private readonly IMessageStore _store;
    private readonly HubConnectionPool _connections;
    private readonly PeerRegistry _peers;
    private readonly NodeEvents _events;
    private readonly ILogger<MessageService> _logger;
    private readonly LanKeyAuthenticator _auth;
    private readonly Func<Exception, string?> _localNetworkHint;
    private readonly ConcurrentDictionary<Guid, int> _attempts = new();
    private readonly ConcurrentDictionary<Guid, byte> _inFlight = new();
    private readonly SemaphoreSlim _retryGate = new(1, 1);
    private readonly SemaphoreSlim _incomingGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _retryLoop;

    public MessageService(NodeIdentity identity, MessengerOptions options, IMessageStore store, HubConnectionPool connections,
        PeerRegistry peers, NodeEvents events, LanKeyAuthenticator auth, ILogger<MessageService> logger,
        Func<Exception, string?>? localNetworkHint = null)
    {
        _identity = identity;
        _options = options;
        _store = store;
        _connections = connections;
        _peers = peers;
        _events = events;
        _auth = auth;
        _logger = logger;
        _localNetworkHint = localNetworkHint ?? LocalNetworkAccess.HintFor;

        _events.MessageReceived += OnRemoteMessage;
        _events.MessageStateChanged += OnRemoteStateChanged;
        _peers.Changed += OnPeerChanged;
    }

    public event EventHandler<ChatMessage>? MessageReceived;
    public event EventHandler<MessageStateChanged>? MessageStateChanged;

    public void Start()
    {
        _retryLoop ??= Task.Run(() => RetryLoopAsync(_cts.Token));
    }

    public async Task<IReadOnlyList<ChatMessage>> SendTextAsync(
        IEnumerable<string> peerNodeIds, string text, CancellationToken ct = default,
        DateTimeOffset? sentUtc = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        var created = new List<ChatMessage>();
        foreach (var peerId in peerNodeIds.Distinct(StringComparer.Ordinal))
        {
            var peer = _peers.Find(peerId);
            if (peer is null)
                continue;

            var message = new ChatMessage
            {
                LocalNodeId = _identity.NodeId,
                PeerNodeId = peerId,
                PeerName = peer.UserName,
                Text = text,
                State = MessageState.Pending,
                IsIncoming = false,
                TimestampUtc = sentUtc ?? DateTimeOffset.UtcNow
            };

            await _store.SaveMessageAsync(message, ct).ConfigureAwait(false);
            created.Add(message);
            await DeliverAsync(message, peer, ct).ConfigureAwait(false);
        }
        return created;
    }

    public async Task RetryPendingAsync(CancellationToken ct = default)
    {
        await _retryGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = await _store.GetPendingAsync(ct).ConfigureAwait(false);
            foreach (var message in pending)
            {
                if (_inFlight.ContainsKey(message.Id))
                    continue;
                if (_peers.Find(message.PeerNodeId) is not { } peer)
                    continue;
                await DeliverAsync(message, peer, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _retryGate.Release();
        }
    }

    public async Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default)
    {
        var pending = await _store.GetPendingAsync(ct).ConfigureAwait(false);
        var message = pending.FirstOrDefault(m => m.Id == messageId);
        if (message is null || _peers.Find(message.PeerNodeId) is not { } peer)
            return false;

        _attempts.TryRemove(messageId, out _);
        await DeliverAsync(message, peer, ct).ConfigureAwait(false);
        return true;
    }

    public async Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default)
    {
        var conversation = await _store.GetConversationAsync(peerNodeId, 200, ct).ConfigureAwait(false);
        var peer = _peers.Find(peerNodeId);
        if (peer is null)
            return;

        foreach (var message in conversation.Where(m => m.IsIncoming && m.State is MessageState.Delivered or MessageState.Read))
        {
            if (message.State == MessageState.Read)
                continue;
            await _store.UpdateMessageStateAsync(message.Id, MessageState.Read, ct).ConfigureAwait(false);
            MessageStateChanged?.Invoke(this, new MessageStateChanged
            {
                MessageId = message.Id,
                PeerNodeId = peerNodeId,
                State = MessageState.Read
            });
            try
            {
                var connection = await _connections.GetAsync(peer, ct).ConfigureAwait(false);
                await connection.InvokeAsync("MarkRead", [message.Id], ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Read receipt for {MessageId} to {Peer} failed", message.Id, peerNodeId);
            }
        }
    }

    public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, CancellationToken ct = default) =>
        _store.GetConversationAsync(peerNodeId, 500, ct);

    public Task<IReadOnlyList<ChatMessage>> GetConversationPageAsync(string peerNodeId, DateTimeOffset before, int limit,
        CancellationToken ct = default) =>
        _store.GetConversationPageAsync(peerNodeId, before.ToUnixTimeMilliseconds(), limit, ct);

    public Task<IReadOnlyList<ChatMessage>> SearchMessagesAsync(string query, string? peerNodeId = null, int limit = 200,
        CancellationToken ct = default) =>
        _store.SearchAsync(query, peerNodeId, limit, ct);

    public Task<IReadOnlyList<ChatMessage>> GetConversationRangeAsync(string peerNodeId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default) =>
        _store.GetConversationRangeAsync(peerNodeId, from.ToUnixTimeMilliseconds(), to.ToUnixTimeMilliseconds(), ct);

    public Task<IReadOnlyList<HistoryPeer>> GetPeersAsync(CancellationToken ct = default) => _store.GetPeersAsync(ct);

    private async Task DeliverAsync(ChatMessage message, PeerInfo peer, CancellationToken ct)
    {
        if (!_inFlight.TryAdd(message.Id, 0))
            return;

        try
        {
            // Outbox and retry calls decide from a Pending snapshot. A first copy can commit Sent and
            // drop its in-flight slot after that snapshot was read, so re-check the stored row under
            // the slot: a delivery that already finished must not put a second copy on the wire.
            if (await _store.GetMessageAsync(message.Id, ct).ConfigureAwait(false) is not { } current ||
                current.State is not (MessageState.Pending or MessageState.Failed))
                return;
            message = current;

            var envelope = new MessageEnvelope
            {
                Id = message.Id,
                FromNodeId = _identity.NodeId,
                FromName = _options.UserName,
                ToNodeIds = [peer.NodeId],
                Text = message.Text,
                TimestampUtc = message.TimestampUtc
            };

            var connection = await _connections.GetAsync(peer, ct).ConfigureAwait(false);
            await connection.InvokeAsync("DeliverMessage", [envelope], ct).ConfigureAwait(false);
            await SetStateAsync(message, MessageState.Sent, ct).ConfigureAwait(false);
            _attempts[message.Id] = 0;
        }
        catch (Exception ex)
        {
            var rejection = DescribeRejection(peer, ex);
            _logger.LogInformation(ex, "Delivery of {MessageId} to {Peer} deferred{Reason}", message.Id, peer.NodeId,
                rejection is null ? "" : $": {rejection}");
            var attempts = _attempts.AddOrUpdate(message.Id, 1, (_, value) => value + 1);
            var state = attempts >= 5 ? MessageState.Failed : message.State;
            if (state != message.State)
                await SetStateAsync(message, state, ct, rejection).ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(message.Id, out _);
        }
    }

    private async Task SetStateAsync(ChatMessage message, MessageState state, CancellationToken ct, string? reason = null)
    {
        await _store.UpdateMessageStateAsync(message.Id, state, ct).ConfigureAwait(false);
        MessageStateChanged?.Invoke(this, new MessageStateChanged
        {
            MessageId = message.Id,
            PeerNodeId = message.PeerNodeId,
            State = state,
            Reason = reason
        });
    }

    /// <summary>
    /// A peer whose signed connection the hub keeps closing because our clocks disagree. Only a
    /// connection the hub closed right after the handshake counts as a rejection: a timeout or a
    /// refused socket just means the peer is offline, which the Pending state already says.
    /// </summary>
    private string? DescribeRejection(PeerInfo peer, Exception error)
    {
        // macOS Local Network permission: discovery sees the peer, every connect fails at once with
        // "No route to host". That is a permission block on this machine, not an offline peer.
        if (_localNetworkHint(error) is { } hint)
            return hint;

        if (!_auth.Enabled || error is not PeerConnectionClosedException)
            return null;

        var skew = Math.Abs(peer.ClockSkewSeconds);
        return skew > LanKeyAuthenticator.ClockSkewToleranceSeconds
            ? $"Peer rejected: clocks differ by {DescribeSkew(skew)}"
            : null;
    }

    private static string DescribeSkew(long seconds)
    {
        if (seconds >= 86400)
        {
            var days = (seconds + 43200) / 86400;
            return days == 1 ? "1 day" : $"{days} days";
        }

        if (seconds >= 3600)
        {
            var hours = seconds / 3600;
            return hours == 1 ? "1 hour" : $"{hours} hours";
        }

        var minutes = Math.Max(1, seconds / 60);
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }

    private async void OnRemoteMessage(object? sender, MessageEnvelope envelope)
    {
        try
        {
            var message = new ChatMessage
            {
                Id = envelope.Id,
                LocalNodeId = _identity.NodeId,
                PeerNodeId = envelope.FromNodeId,
                PeerName = envelope.FromName,
                Text = envelope.Text,
                TimestampUtc = envelope.TimestampUtc,
                State = MessageState.Delivered,
                IsIncoming = true
            };

            // Two copies of the same envelope (a sender resending after a lost ack) must not produce
            // two rows or two UI events; the store reports whether this id was new, and the gate keeps
            // concurrent duplicates from both seeing it as new.
            bool isNew;
            await _incomingGate.WaitAsync().ConfigureAwait(false);
            try
            {
                isNew = await _store.SaveMessageAsync(message).ConfigureAwait(false);
            }
            finally
            {
                _incomingGate.Release();
            }

            if (isNew)
                MessageReceived?.Invoke(this, message);

            if (_peers.Find(envelope.FromNodeId) is { } peer)
            {
                var connection = await _connections.GetAsync(peer).ConfigureAwait(false);
                await connection.InvokeAsync("Acknowledge", [envelope.Id]).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process incoming message {MessageId}", envelope.Id);
        }
    }

    private async void OnRemoteStateChanged(object? sender, MessageStateChanged change)
    {
        try
        {
            await _store.UpdateMessageStateAsync(change.MessageId, change.State).ConfigureAwait(false);
            MessageStateChanged?.Invoke(this, change);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update state of {MessageId}", change.MessageId);
        }
    }

    private void OnPeerChanged(object? sender, PeerChange change)
    {
        // Retry only when the peer set actually changes: heartbeats raise Changed on every HELLO
        // and made the outbox resend messages that were still being delivered.
        if (!change.IsNew && !change.Removed)
            return;

        _ = Task.Run(async () =>
        {
            try { await RetryPendingAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogDebug(ex, "Retry on peer discovery failed"); }
        });
    }

    private async Task RetryLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_options.OutboxRetryInterval, _options.TimeProvider);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await RetryPendingAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Retry loop failed");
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
        if (_retryLoop is not null)
        {
            try { await _retryLoop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        _events.MessageReceived -= OnRemoteMessage;
        _events.MessageStateChanged -= OnRemoteStateChanged;
        _peers.Changed -= OnPeerChanged;
        _cts.Dispose();
    }
}

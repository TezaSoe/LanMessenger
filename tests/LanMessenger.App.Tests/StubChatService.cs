using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Storage;

namespace LanMessenger.App.Tests;

/// <summary>A chat service for view-model tests: peers and messages are raised by hand.</summary>
internal sealed class StubChatService : IChatService
{
    private readonly List<ChatMessage> _history = [];

    public PeerInfo Self { get; } = new()
    {
        NodeId = "self",
        UserName = "Me",
        HostName = "me"
    };

    public PeerRegistry Peers { get; } = new();
    public AppSettings Settings { get; } = new();

    public event EventHandler<PeerChange>? PeerChanged;
    public event EventHandler<ChatMessage>? MessageReceived;
#pragma warning disable CS0067 // the interface requires them; these tests never raise these.
    public event EventHandler<MessageStateChanged>? MessageStateChanged;
    public event EventHandler<FileOfferDto>? FileOfferReceived;
    public event EventHandler<TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

    private readonly Dictionary<string, PeerInfo> _joined = [];

    /// <summary>What an earlier session saved.</summary>
    public List<HistoryPeer> HistoryPeers { get; } = [];
    public List<string> SentTo { get; } = [];
    public List<string> MarkedRead { get; } = [];

    public void Join(string nodeId, string userName, string host = "host")
    {
        var peer = new PeerInfo
        {
            NodeId = nodeId,
            UserName = userName,
            HostName = host,
            Os = "Linux",
            LastSeenUtc = DateTimeOffset.UtcNow.AddSeconds(1)
        };
        _joined[nodeId] = peer;
        PeerChanged?.Invoke(this, new PeerChange(peer, Removed: false, IsNew: true));
    }

    public void Leave(string nodeId) =>
        PeerChanged?.Invoke(this, new PeerChange(_joined[nodeId], Removed: true));

    public void AddHistory(ChatMessage message) => _history.Add(message);

    public Task<IReadOnlyList<HistoryPeer>> GetHistoryPeersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<HistoryPeer>>(HistoryPeers);

    /// <summary>The state of a saved message changes, as after an attempt to send it.</summary>
    public void ChangeState(ChatMessage message, MessageState state, string? reason = null)
    {
        _history[_history.FindIndex(m => m.Id == message.Id)] = message with { State = state };
        MessageStateChanged?.Invoke(this, new MessageStateChanged
        {
            MessageId = message.Id, PeerNodeId = message.PeerNodeId, State = state, Reason = reason
        });
    }

    public void OfferIncoming(FileOfferDto offer) => FileOfferReceived?.Invoke(this, offer);

    public void ReportTransfer(TransferProgress progress) => TransferProgressChanged?.Invoke(this, progress);

    public void Deliver(ChatMessage message)
    {
        _history.Add(message);
        MessageReceived?.Invoke(this, message);
    }

    public Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text,
        CancellationToken ct = default, DateTimeOffset? sentUtc = null)
    {
        SentTo.AddRange(peerNodeIds);
        var sent = peerNodeIds.Select(id => new ChatMessage
        {
            Id = Guid.NewGuid(), LocalNodeId = Self.NodeId, PeerNodeId = id, PeerName = id, Text = text,
            TimestampUtc = sentUtc ?? DateTimeOffset.UtcNow, State = MessageState.Delivered
        }).ToList();
        _history.AddRange(sent);
        return Task.FromResult<IReadOnlyList<ChatMessage>>(sent);
    }

    public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ChatMessage>>(_history.Where(m => m.PeerNodeId == peerNodeId).ToList());

    public Task<IReadOnlyList<ChatMessage>> GetConversationRangeAsync(string peerNodeId, DateTimeOffset from,
        DateTimeOffset to, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ChatMessage>>(_history
            .Where(m => m.PeerNodeId == peerNodeId && m.TimestampUtc >= from && m.TimestampUtc <= to).ToList());

    /// <summary>When set, each search waits for it: a slow disk.</summary>
    public Task? SearchGate { get; set; }

    public async Task<IReadOnlyList<ChatMessage>> SearchMessagesAsync(string query, string? peerNodeId = null,
        int limit = 200, CancellationToken ct = default)
    {
        if (SearchGate is { } gate)
            await gate;
        return _history.Where(m => (peerNodeId is null || m.PeerNodeId == peerNodeId) && m.Text.Contains(query))
            .OrderByDescending(m => m.TimestampUtc).Take(limit).Reverse().ToList();
    }

    public Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TransferRecord>>([]);

    public bool IsTransferHeld(Guid transferId) => false;

    public event EventHandler<LanMessenger.Core.Messaging.PeerTyping>? PeerTypingChanged;
    public event EventHandler<string>? ConnectionNotice;
    public void RaiseConnectionNotice(string text) => ConnectionNotice?.Invoke(this, text);

    /// <summary>"node-a:on" / "node-a:off" in the order the notices went out.</summary>
    public List<string> TypingSent { get; } = [];

    public void RaiseTyping(string nodeId, bool typing) => PeerTypingChanged?.Invoke(this, new(nodeId, typing));

    public Task NotifyTypingAsync(string peerNodeId, bool typing)
    {
        TypingSent.Add($"{peerNodeId}:{(typing ? "on" : "off")}");
        return Task.CompletedTask;
    }

    public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
    public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default)
    {
        MarkedRead.Add(peerNodeId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds,
        IEnumerable<string> paths, CancellationToken ct = default, DateTimeOffset? createdUtc = null,
        Action<string>? onMissingSource = null) =>
        Task.FromResult<IReadOnlyList<FileOfferDto>>([]);

    public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
    public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
    public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
    public void CancelTransfer(Guid transferId)
    {
    }

    public Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Action<AppSettings>? Saved { get; set; }

    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        Saved?.Invoke(settings);
        return Task.CompletedTask;
    }
    public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode, CancellationToken ct = default) => Task.CompletedTask;
}

using LanMessenger.Core.Hubs;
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

    Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text, CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, CancellationToken ct = default);
    Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId, CancellationToken ct = default);
    Task RetryPendingAsync(CancellationToken ct = default);
    Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default);
    Task RefreshPeersAsync(CancellationToken ct = default);
    Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default);
    Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds, IEnumerable<string> paths, CancellationToken ct = default);
    Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default);
    Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default);
    Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default);
    void CancelTransfer(Guid transferId);
    Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default);
    Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default);
}

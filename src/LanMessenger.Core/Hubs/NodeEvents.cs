using LanMessenger.Core.Messaging;
using LanMessenger.Core.Models;

namespace LanMessenger.Core.Hubs;

/// <summary>Fan-out point for events arriving from the hub.</summary>
public sealed class NodeEvents
{
    public event EventHandler<MessageEnvelope>? MessageReceived;
    public event EventHandler<MessageStateChanged>? MessageStateChanged;
    public event EventHandler<FileOfferDto>? FileOfferReceived;
    public event EventHandler<FileOfferResponse>? FileOfferAnswered;
    public event EventHandler<TransferStatus>? TransferStatusReceived;
    public event EventHandler<(Guid TransferId, string FromNodeId)>? TransferCancelled;

    public event EventHandler<PeerTyping>? TypingReceived;

    internal void RaiseTyping(PeerTyping typing) => TypingReceived?.Invoke(this, typing);
    internal void RaiseMessage(MessageEnvelope envelope) => MessageReceived?.Invoke(this, envelope);
    internal void RaiseState(MessageStateChanged change) => MessageStateChanged?.Invoke(this, change);
    internal void RaiseOffer(FileOfferDto offer) => FileOfferReceived?.Invoke(this, offer);
    internal void RaiseAnswer(FileOfferResponse response) => FileOfferAnswered?.Invoke(this, response);
    internal void RaiseTransferStatus(TransferStatus status) => TransferStatusReceived?.Invoke(this, status);
    internal void RaiseTransferCancelled(Guid transferId, string fromNodeId) =>
        TransferCancelled?.Invoke(this, (transferId, fromNodeId));
}

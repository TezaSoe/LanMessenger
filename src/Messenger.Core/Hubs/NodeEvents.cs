using Messenger.Core.Models;

namespace Messenger.Core.Hubs;

/// <summary>Fan-out point for events arriving from the hub.</summary>
public sealed class NodeEvents
{
    public event EventHandler<MessageEnvelope>? MessageReceived;
    public event EventHandler<MessageStateChanged>? MessageStateChanged;
    public event EventHandler<FileOfferDto>? FileOfferReceived;
    public event EventHandler<FileOfferResponse>? FileOfferAnswered;

    internal void RaiseMessage(MessageEnvelope envelope) => MessageReceived?.Invoke(this, envelope);
    internal void RaiseState(MessageStateChanged change) => MessageStateChanged?.Invoke(this, change);
    internal void RaiseOffer(FileOfferDto offer) => FileOfferReceived?.Invoke(this, offer);
    internal void RaiseAnswer(FileOfferResponse response) => FileOfferAnswered?.Invoke(this, response);
}

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Messaging;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;

namespace LanMessenger.Core.Hubs;

public sealed class MessengerHub : Hub
{
    public const string NodeIdItem = "nodeId";

    private readonly NodeIdentity _identity;
    private readonly PeerRegistry _peers;
    private readonly LanKeyAuthenticator _auth;
    private readonly NodeEvents _events;
    private readonly ILogger<MessengerHub> _logger;

    public MessengerHub(NodeIdentity identity, PeerRegistry peers, LanKeyAuthenticator auth, NodeEvents events,
        ILogger<MessengerHub> logger)
    {
        _identity = identity;
        _peers = peers;
        _auth = auth;
        _events = events;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        var query = http?.Request.Query;
        var nodeId = query?["nodeId"].ToString() ?? "";
        var tsRaw = query?["ts"].ToString();
        var sig = query?["sig"].ToString() ?? "";

        // With no LAN key there is no signature, so the timestamp proves nothing and is not checked:
        // a peer whose clock is days off must still connect. With a key, a large skew is a rejection
        // (it bounds signature replay) and is logged, because the peer only sees a closed socket.
        var auth = _auth.VerifyConnection(nodeId, tsRaw, sig);
        var rejection =
            string.IsNullOrWhiteSpace(nodeId) ? "node id missing"
            : nodeId == _identity.NodeId ? "node id is our own"
            : !auth.Ok ? auth.Reason
            : _peers.Find(nodeId) is null ? "unknown peer"
            : null;

        if (rejection is not null)
        {
            _logger.LogWarning("Rejected connection from {NodeId} ({Address}): {Reason}",
                string.IsNullOrWhiteSpace(nodeId) ? "(none)" : nodeId,
                http?.Connection.RemoteIpAddress?.ToString() ?? "unknown address",
                rejection);
            Context.Abort();
            return;
        }

        Context.Items[NodeIdItem] = nodeId;
        await base.OnConnectedAsync();
    }

    private string ConnectedNodeId =>
        Context.Items.TryGetValue(NodeIdItem, out var value) && value is string id
            ? id
            : throw new HubException("unauthenticated");

    private void EnsureSender(string senderNodeId)
    {
        if (!string.Equals(senderNodeId, ConnectedNodeId, StringComparison.Ordinal))
            throw new HubException("sender does not match connection");
    }

    public Task DeliverMessage(MessageEnvelope message)
    {
        EnsureSender(message.FromNodeId);
        if (message.Text.Length > 100_000)
            throw new HubException("message too large");
        if (message.ToNodeIds.Contains(_identity.NodeId, StringComparer.Ordinal))
            _events.RaiseMessage(message);
        return Task.CompletedTask;
    }

    public Task Acknowledge(Guid messageId)
    {
        _events.RaiseState(new MessageStateChanged
        {
            MessageId = messageId,
            PeerNodeId = ConnectedNodeId,
            State = MessageState.Delivered
        });
        return Task.CompletedTask;
    }

    public Task MarkRead(Guid messageId)
    {
        _events.RaiseState(new MessageStateChanged
        {
            MessageId = messageId,
            PeerNodeId = ConnectedNodeId,
            State = MessageState.Read
        });
        return Task.CompletedTask;
    }

    /// <summary>The connected peer is writing to us, or stopped. Since 1.2.0; see TypingNotifier.HubMethod.</summary>
    public Task SetTyping(bool typing)
    {
        _events.RaiseTyping(new PeerTyping(ConnectedNodeId, typing));
        return Task.CompletedTask;
    }

    public Task OfferFile(FileOfferDto offer)
    {
        EnsureSender(offer.FromNodeId);
        if (offer.Files.Count > 1000)
            throw new HubException("too many files");
        _logger.LogInformation(
            "Offer {TransferId} from {PeerNodeId} ({PeerName}) reached the hub: {Title} ({FileCount} file(s)).",
            offer.TransferId, ConnectedNodeId, offer.FromName, offer.Title, offer.Files.Count);
        _events.RaiseOffer(offer);
        return Task.CompletedTask;
    }

    public Task RespondToOffer(Guid transferId, string fromNodeId, bool accepted)
    {
        EnsureSender(fromNodeId);
        _events.RaiseAnswer(new FileOfferResponse(transferId, ConnectedNodeId, accepted));
        return Task.CompletedTask;
    }

    /// <summary>The receiver of a transfer reports accept / progress / complete / reject back to the sender.</summary>
    public Task ReportTransferStatus(TransferStatus status)
    {
        EnsureSender(status.FromNodeId);
        _events.RaiseTransferStatus(status);
        return Task.CompletedTask;
    }

    /// <summary>The sender cancelled a transfer they had offered to us.</summary>
    public Task CancelTransfer(Guid transferId, string fromNodeId)
    {
        EnsureSender(fromNodeId);
        _events.RaiseTransferCancelled(transferId, fromNodeId);
        return Task.CompletedTask;
    }
}

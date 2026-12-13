using Microsoft.AspNetCore.SignalR;
using Messenger.Core.Models;
using Messenger.Core.Peers;
using Messenger.Core.Security;

namespace Messenger.Core.Hubs;

public sealed class MessengerHub : Hub
{
    public const string NodeIdItem = "nodeId";

    private readonly NodeIdentity _identity;
    private readonly PeerRegistry _peers;
    private readonly LanKeyAuthenticator _auth;
    private readonly NodeEvents _events;

    public MessengerHub(NodeIdentity identity, PeerRegistry peers, LanKeyAuthenticator auth, NodeEvents events)
    {
        _identity = identity;
        _peers = peers;
        _auth = auth;
        _events = events;
    }

    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        var query = http?.Request.Query;
        var nodeId = query?["nodeId"].ToString();
        var tsRaw = query?["ts"].ToString();
        var sig = query?["sig"].ToString() ?? "";

        if (string.IsNullOrWhiteSpace(nodeId) ||
            !long.TryParse(tsRaw, out var ts) ||
            nodeId == _identity.NodeId ||
            !_auth.VerifyConnectionSignature(nodeId, ts, sig) ||
            _peers.Find(nodeId) is null)
        {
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

    public Task OfferFile(FileOfferDto offer)
    {
        EnsureSender(offer.FromNodeId);
        if (offer.Files.Count > 1000)
            throw new HubException("too many files");
        _events.RaiseOffer(offer);
        return Task.CompletedTask;
    }

    public Task RespondToOffer(Guid transferId, string fromNodeId, bool accepted)
    {
        EnsureSender(fromNodeId);
        _events.RaiseAnswer(new FileOfferResponse(transferId, ConnectedNodeId, accepted));
        return Task.CompletedTask;
    }
}

using LanMessenger.Core.Hosting;
using LanMessenger.Core.Models;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;

namespace LanMessenger.Core.Tests;

/// <summary>A node id with a key of its own and no services: a visitor, or an attacker.</summary>
public sealed class TestPeer : IDisposable
{
    private TestPeer(NodeIdentity identity, IdentityKey key, SecureConnector connector, string name)
    {
        Key = key;
        Connector = connector;
        Info = new PeerInfo
        {
            NodeId = identity.NodeId, UserName = name, HostName = "host", HubPort = 1,
            Addresses = ["127.0.0.1"], LastSeenUtc = DateTimeOffset.UtcNow.AddHours(1)
        };
    }

    public IdentityKey Key { get; }
    public SecureConnector Connector { get; }
    public PeerInfo Info { get; }

    /// <param name="nodeId">Claims this node id instead of a new one.</param>
    public static TestPeer Create(TestCluster cluster, string name, string? lanKey = null, string? nodeId = null)
    {
        var folder = Path.Combine(cluster.Root, name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        if (nodeId is not null)
            File.WriteAllText(Path.Combine(folder, "node-id.txt"), nodeId);
        var identity = NodeIdentity.LoadOrCreate(folder);
        var key = IdentityKey.LoadOrCreate(folder);
        return new TestPeer(identity, key, new SecureConnector(identity, key, PeerKeyStore.Load(folder),
            new LanKeyAuthenticator(lanKey), new PeerRegistry(), Options()), name);
    }

    public static SecureConnector ConnectorFor(NodeIdentity identity, string folder) =>
        new(identity, IdentityKey.LoadOrCreate(folder), PeerKeyStore.Load(folder), new LanKeyAuthenticator(null),
            new PeerRegistry(), Options());

    private static MessengerOptions Options() => new() { ConnectTimeout = TimeSpan.FromSeconds(30) };

    public static PeerInfo InfoOf(MessengerNode node, int? port = null) => node.Self with
    {
        Addresses = ["127.0.0.1"], HubPort = port ?? node.Options.HubPort
    };

    public HttpClient ClientFor(MessengerNode node) => Client(Connector, node);

    public static HttpClient ClientOf(MessengerNode from, MessengerNode to) => Client(from.Connector, to);

    private static HttpClient Client(SecureConnector connector, MessengerNode to) =>
        new(connector.CreateHandler(_ => InfoOf(to))) { BaseAddress = SecureConnector.UrlFor(to.Self.NodeId, "/") };

    public void Dispose() => Key.Dispose();
}

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;

namespace LanMessenger.Core.Security;

/// <summary>The node at the other end of an accepted connection. A feature of every request.</summary>
public sealed record ConnectedPeer(string NodeId, string KeyId);

/// <summary>
/// The only way from one node to another: TLS 1.2 or 1.3 with the identity keys of both sides, then
/// <see cref="ConnectionCheck"/>. Messages and file downloads use it for every connection.
/// </summary>
public sealed class SecureConnector(NodeIdentity identity, IdentityKey key, PeerKeyStore peerKeys,
    LanKeyAuthenticator lanKey, PeerRegistry peers, MessengerOptions options)
{
    // Written out on purpose: "let the system choose" could still allow TLS 1.0 on an old system.
    private const SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;
    private const string HostSuffix = ".peer.invalid";

    /// <summary>
    /// An address that names the node, not a computer. The scheme is http because encryption happens
    /// below it, in <see cref="ConnectAsync"/>; no other handler can reach the name (RFC 6761, "invalid").
    /// </summary>
    public static Uri UrlFor(string nodeId, string path) =>
        new($"http://{(Guid.TryParseExact(nodeId, "N", out _) ? nodeId : "unknown")}{HostSuffix}{path}");

    /// <summary>An HTTP handler whose connections all come from this class.</summary>
    public SocketsHttpHandler CreateHandler(Func<string, PeerInfo?> find) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = options.ConnectTimeout,
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var peer = host.EndsWith(HostSuffix, StringComparison.Ordinal) ? find(host[..^HostSuffix.Length]) : null;
            return peer is null
                ? throw new SocketException((int)SocketError.HostNotFound)
                : await ConnectAsync(peer, ct).ConfigureAwait(false);
        }
    };

    /// <summary>A connection to this peer and nobody else, ready for the first HTTP byte.</summary>
    public async Task<Stream> ConnectAsync(PeerInfo peer, CancellationToken ct)
    {
        if (!Guid.TryParseExact(peer.NodeId, "N", out _))
            throw PeerRefusedException.Here(PeerRefusal.WrongNode, peer.UserName);

        var address = NetworkAddresses.BestPeerAddress(peer.Addresses) ?? peer.PrimaryAddress;
        var client = IPAddress.TryParse(address, out var ip) ? new TcpClient(ip.AddressFamily) : new TcpClient();
        SslStream? tls = null;
        try
        {
            client.NoDelay = true;
            await client.ConnectAsync(address, peer.HubPort, ct).ConfigureAwait(false);
            tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            try
            {
                await tls.AuthenticateAsClientAsync(ClientOptions(), ct).ConfigureAwait(false);
            }
            catch (AuthenticationException ex)
            {
                // 1.2.0 answers the first TLS message with plain HTTP.
                throw PeerRefusedException.Here(PeerRefusal.NotEncrypted, peer.UserName, ex);
            }

            RequireStrongSuite(tls.NegotiatedCipherSuite);
            var keyId = IdentityKey.KeyIdOf(AsCertificate2(tls.RemoteCertificate!));
            if (keyId == key.KeyId)
                throw PeerRefusedException.Here(PeerRefusal.WrongNode, peer.UserName);
            await ConnectionCheck.AsClientAsync(tls, identity.NodeId, peer.NodeId, peer.UserName, lanKey.Key,
                new(key.KeyId, keyId, tls.SslProtocol, tls.NegotiatedCipherSuite),
                () => peerKeys.Accept(peer.NodeId, keyId), ct).ConfigureAwait(false);
            return tls;
        }
        catch
        {
            if (tls is not null)
                await tls.DisposeAsync().ConfigureAwait(false);
            client.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The listening side, called for a connection whose TLS handshake is done. Throws when the
    /// connection must end.
    /// </summary>
    public async Task<ConnectedPeer> AcceptAsync(ConnectionContext connection)
    {
        // Real time, not the clock of the options: a silent stranger must not hold a connection.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
        deadline.CancelAfter(HandshakeTimeout);

        var tls = connection.Features.GetRequiredFeature<ITlsHandshakeFeature>();
        var suite = tls.NegotiatedCipherSuite ?? throw new AuthenticationException("cipher suite not known");
        RequireStrongSuite(suite);
        var certificate = connection.Features.GetRequiredFeature<ITlsConnectionFeature>().ClientCertificate
                          ?? throw new AuthenticationException("no client certificate");
        var keyId = IdentityKey.KeyIdOf(certificate);
        var nodeId = await ConnectionCheck.AsServerAsync(connection.Transport, identity.NodeId, lanKey.Key,
            new(key.KeyId, keyId, tls.Protocol, suite), id => Judge(id, keyId), deadline.Token).ConfigureAwait(false);
        return new ConnectedPeer(nodeId, keyId);
    }

    private PeerRefusal? Judge(string nodeId, string keyId)
    {
        // A key is remembered only for a node that announced itself; otherwise anybody could fill the list.
        if (peerKeys.Find(nodeId) is null && peers.Find(nodeId) is null)
            return PeerRefusal.Unknown;
        return peerKeys.Accept(nodeId, keyId) ? null : PeerRefusal.KeyChanged;
    }

    private TimeSpan HandshakeTimeout =>
        options.ConnectTimeout > TimeSpan.FromSeconds(5) ? options.ConnectTimeout : TimeSpan.FromSeconds(5);

    public TlsHandshakeCallbackOptions ServerOptions() => new()
    {
        HandshakeTimeout = HandshakeTimeout,
        OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
        {
            ServerCertificate = key.Certificate,
            ClientCertificateRequired = true,
            EnabledSslProtocols = Protocols,
            AllowTlsResume = false,
            AllowRenegotiation = false,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            RemoteCertificateValidationCallback = (_, certificate, _, _) => IsIdentityKey(certificate)
        })
    };

    private SslClientAuthenticationOptions ClientOptions() => new()
    {
        TargetHost = "peer.invalid",
        EnabledSslProtocols = Protocols,
        AllowTlsResume = false,
        AllowRenegotiation = false,
        ClientCertificates = [key.Certificate],
        LocalCertificateSelectionCallback = (_, _, _, _, _) => key.Certificate,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, certificate, _, _) => IsIdentityKey(certificate)
    };

    /// <summary>
    /// Nobody signs these certificates, so there is no chain to check, and dates would only bring back
    /// trouble with wrong clocks. TLS proves that the peer has the private key; whose key it is, is
    /// decided by the check that follows.
    /// </summary>
    private static bool IsIdentityKey(X509Certificate? certificate) =>
        certificate is not null &&
        AsCertificate2(certificate).GetECDsaPublicKey() is { } publicKey &&
        Disposing(publicKey, k => k.KeySize == 256);

    private static T Disposing<TKey, T>(TKey value, Func<TKey, T> read) where TKey : IDisposable
    {
        using (value)
            return read(value);
    }

    private static X509Certificate2 AsCertificate2(X509Certificate certificate) =>
        certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());

    /// <summary>
    /// Forward secrecy and authenticated encryption only. Checked afterwards, because Windows and macOS
    /// do not let an app choose the suites.
    /// </summary>
    internal static void RequireStrongSuite(TlsCipherSuite suite)
    {
        if (suite is TlsCipherSuite.TLS_AES_128_GCM_SHA256 or TlsCipherSuite.TLS_AES_256_GCM_SHA384
            or TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256
            or TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256 or TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384
            or TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256)
            return;
        throw new AuthenticationException($"The cipher suite {suite} is not strong enough.");
    }
}

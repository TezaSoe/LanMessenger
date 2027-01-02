using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace LanMessenger.Core.Security;

/// <summary>
/// The exchange inside a new TLS connection, before the first HTTP byte:
/// <code>
/// client: version, mode, node id, nonce
/// server: version, mode, node id, nonce, proof      or  0, reason
/// client: proof
/// server: 1                                         or  0, reason
/// </code>
/// With a LAN key each proof is an HMAC over both public keys as that side saw them in TLS, both first
/// messages and the negotiated TLS version and cipher suite. Somebody in the middle has to show a key of
/// his own, so the two sides do not see the same keys and the proofs do not fit. The nonces make a
/// recorded exchange useless. Without a LAN key the proofs are empty (zeros) and only the remembered keys count.
/// </summary>
internal static class ConnectionCheck
{
    public const byte Version = 1;
    public const int NonceSize = 32, ProofSize = 32, HelloSize = 2 + 16 + NonceSize;
    private const byte Refused = 0, Done = 1;

    /// <summary>What TLS settled on, as one side sees it.</summary>
    public readonly record struct Channel(string OwnKeyId, string PeerKeyId, SslProtocols Protocol, TlsCipherSuite Suite);

    private static byte[] Hello(string nodeId, byte[]? lanKey) =>
        [Version, (byte)(lanKey is null ? 0 : 1), .. Guid.ParseExact(nodeId, "N").ToByteArray(), .. RandomNumberGenerator.GetBytes(NonceSize)];

    private static string NodeIdOf(byte[] hello) => new Guid(hello.AsSpan(2, 16)).ToString("N");

    internal static byte[] Proof(byte[]? lanKey, bool ofClient, string clientKeyId, string serverKeyId,
        byte[] clientHello, byte[] serverHello, SslProtocols protocol, TlsCipherSuite suite)
    {
        if (lanKey is null)
            return new byte[ProofSize];
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, lanKey, 32, info: "LAN Messenger connection check v1"u8.ToArray());
        var numbers = new byte[9];
        numbers[0] = (byte)(ofClient ? 1 : 2);
        BinaryPrimitives.WriteInt32BigEndian(numbers.AsSpan(1), (int)protocol);
        BinaryPrimitives.WriteInt32BigEndian(numbers.AsSpan(5), (int)suite);
        // Every part has a fixed size, so two different inputs never give the same bytes.
        byte[] text = [.. numbers, .. Convert.FromHexString(clientKeyId), .. Convert.FromHexString(serverKeyId), .. clientHello, .. serverHello];
        return HMACSHA256.HashData(key, text);
    }

    /// <summary>
    /// The connecting side. <paramref name="accept"/> decides about the key after the proof and before this
    /// side proves anything.
    /// </summary>
    public static async Task AsClientAsync(Stream stream, string ownNodeId, string peerNodeId, string peerName,
        byte[]? lanKey, Channel channel, Func<bool> accept, CancellationToken ct)
    {
        var hello = Hello(ownNodeId, lanKey);
        await stream.WriteAsync(hello, ct).ConfigureAwait(false);

        var first = await ReadAnswerAsync(stream, peerName, ct).ConfigureAwait(false);
        if (first != Version)
            throw PeerRefusedException.Here(PeerRefusal.Version, peerName);
        var rest = new byte[HelloSize - 1 + ProofSize];
        await stream.ReadExactlyAsync(rest, ct).ConfigureAwait(false);
        byte[] serverHello = [first, .. rest.AsSpan(0, HelloSize - 1)];

        if (serverHello[1] != hello[1])
            throw PeerRefusedException.Here(PeerRefusal.LanKey, peerName);
        if (NodeIdOf(serverHello) != peerNodeId)
            throw PeerRefusedException.Here(PeerRefusal.WrongNode, peerName);
        byte[] Expected(bool ofClient) => Proof(lanKey, ofClient, channel.OwnKeyId, channel.PeerKeyId, hello, serverHello, channel.Protocol, channel.Suite);
        if (!CryptographicOperations.FixedTimeEquals(rest.AsSpan(HelloSize - 1), Expected(ofClient: false)))
            throw PeerRefusedException.Here(PeerRefusal.LanKey, peerName);
        if (!accept())
            throw PeerRefusedException.Here(PeerRefusal.KeyChanged, peerName);

        await stream.WriteAsync(Expected(ofClient: true), ct).ConfigureAwait(false);
        if (await ReadAnswerAsync(stream, peerName, ct).ConfigureAwait(false) != Done)
            throw PeerRefusedException.Here(PeerRefusal.Version, peerName);
    }

    /// <summary>One byte, or the reason when the other side refuses.</summary>
    private static async Task<byte> ReadAnswerAsync(Stream stream, string peerName, CancellationToken ct)
    {
        var one = new byte[1];
        await stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
        if (one[0] != Refused)
            return one[0];
        await stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
        throw PeerRefusedException.There((PeerRefusal)one[0], peerName);
    }

    /// <summary>
    /// The listening side. Returns the node id that connected; <paramref name="accept"/> gives a reason
    /// to refuse it, or null. Nothing is sent after a refusal except its reason.
    /// </summary>
    public static async Task<string> AsServerAsync(IDuplexPipe pipe, string ownNodeId, byte[]? lanKey, Channel channel,
        Func<string, PeerRefusal?> accept, CancellationToken ct)
    {
        async Task<PeerRefusedException> RefuseAsync(PeerRefusal reason, string nodeId)
        {
            await pipe.Output.WriteAsync(new byte[] { Refused, (byte)reason }, ct).ConfigureAwait(false);
            return PeerRefusedException.Here(reason, nodeId);
        }

        // The version first: another one may have a first message of another size.
        var start = await ReadAsync(pipe.Input, 1, ct).ConfigureAwait(false);
        if (start[0] != Version)
            throw await RefuseAsync(PeerRefusal.Version, "an unknown node").ConfigureAwait(false);
        byte[] clientHello = [Version, .. await ReadAsync(pipe.Input, HelloSize - 1, ct).ConfigureAwait(false)];
        var nodeId = NodeIdOf(clientHello);
        var hello = Hello(ownNodeId, lanKey);
        if (clientHello[1] != hello[1])
            throw await RefuseAsync(PeerRefusal.LanKey, nodeId).ConfigureAwait(false);
        if (nodeId == ownNodeId || channel.PeerKeyId == channel.OwnKeyId)
            throw await RefuseAsync(PeerRefusal.WrongNode, nodeId).ConfigureAwait(false);

        byte[] Expected(bool ofClient) => Proof(lanKey, ofClient, channel.PeerKeyId, channel.OwnKeyId, clientHello, hello, channel.Protocol, channel.Suite);
        await pipe.Output.WriteAsync((byte[])[.. hello, .. Expected(ofClient: false)], ct).ConfigureAwait(false);

        var proof = await ReadAsync(pipe.Input, ProofSize, ct).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(proof, Expected(ofClient: true)))
            throw await RefuseAsync(PeerRefusal.LanKey, nodeId).ConfigureAwait(false);
        if (accept(nodeId) is { } reason)
            throw await RefuseAsync(reason, nodeId).ConfigureAwait(false);

        await pipe.Output.WriteAsync(new byte[] { Done }, ct).ConfigureAwait(false);
        return nodeId;
    }

    private static async Task<byte[]> ReadAsync(PipeReader reader, int size, CancellationToken ct)
    {
        var result = await reader.ReadAtLeastAsync(size, ct).ConfigureAwait(false);
        if (result.Buffer.Length < size)
            throw new EndOfStreamException("The connection ended during the check.");
        var part = result.Buffer.Slice(0, size);
        var bytes = part.ToArray();
        reader.AdvanceTo(part.End);
        return bytes;
    }
}

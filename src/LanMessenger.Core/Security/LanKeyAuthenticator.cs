using System.Security.Cryptography;
using System.Text;

namespace LanMessenger.Core.Security;

/// <summary>
/// Symmetric authentication for discovery packets and SignalR connections.
/// With no LAN key configured both sides are unauthenticated but still validated
/// structurally; with a key every packet and connection carries an HMAC.
/// </summary>
public sealed class LanKeyAuthenticator
{
    private readonly byte[]? _key;
    private readonly string? _lanKey;

    public LanKeyAuthenticator(string? lanKey)
    {
        _lanKey = string.IsNullOrWhiteSpace(lanKey) ? null : lanKey;
        if (!string.IsNullOrWhiteSpace(lanKey))
            _key = SHA256.HashData(Encoding.UTF8.GetBytes(lanKey));
    }

    /// <summary>The configured LAN key as text, or null when packets are unsigned.</summary>
    public string? LanKey => _lanKey;

    public bool Enabled => _key is not null;

    public string Sign(string canonicalPayload)
    {
        if (_key is null)
            return string.Empty;
        using var hmac = new HMACSHA256(_key);
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonicalPayload)));
    }

    public bool Verify(string canonicalPayload, string signature)
    {
        if (_key is null)
            return string.IsNullOrEmpty(signature);
        if (string.IsNullOrEmpty(signature))
            return false;
        var expected = Sign(canonicalPayload);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
    }

    /// <summary>How far a peer's clock may be from ours when a LAN key is set.</summary>
    public const long ClockSkewToleranceSeconds = 300;

    public string BuildConnectionSignature(string nodeId, long unixSeconds) =>
        Sign($"connect\n{nodeId}\n{unixSeconds}");

    /// <summary>
    /// Checks a connection's timestamp and signature. Without a key the timestamp proves nothing
    /// (anything can be stamped with anything), so it is not checked at all: a machine with a wrong
    /// clock must still connect. With a key the timestamp bounds replay of a stolen signature, so a
    /// large skew rejects the connection, and the result says why.
    /// </summary>
    public ConnectionAuth VerifyConnection(string nodeId, string? timestamp, string signature)
    {
        if (_key is null)
            return ConnectionAuth.Accepted;

        if (!long.TryParse(timestamp, out var unixSeconds))
            return new ConnectionAuth(false, AuthFailure.MissingTimestamp, 0, "connection timestamp missing");

        var skew = unixSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(skew) > ClockSkewToleranceSeconds)
        {
            return new ConnectionAuth(false, AuthFailure.ClockSkew, skew,
                $"clock skew {Math.Abs(skew)} s: peer clock is {Math.Abs(skew)} s " +
                $"{(skew > 0 ? "ahead of" : "behind")} this machine (tolerance {ClockSkewToleranceSeconds} s)");
        }

        return Verify($"connect\n{nodeId}\n{unixSeconds}", signature)
            ? ConnectionAuth.Accepted
            : new ConnectionAuth(false, AuthFailure.BadSignature, skew, "connection signature mismatch");
    }

    public bool VerifyConnectionSignature(string nodeId, long unixSeconds, string signature) =>
        VerifyConnection(nodeId, unixSeconds.ToString(), signature).Ok;

    public string BuildDownloadSignature(string nodeId, long unixSeconds) =>
        Sign($"download\n{nodeId}\n{unixSeconds}");

    public bool VerifyDownloadSignature(string nodeId, long unixSeconds, string signature)
    {
        // Same rule as connections: the timestamp only bounds replay of a signature, so it means
        // nothing without a key and must not reject a peer whose clock is wrong.
        if (_key is not null &&
            Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unixSeconds) > ClockSkewToleranceSeconds)
            return false;

        return Verify($"download\n{nodeId}\n{unixSeconds}", signature);
    }
}

public enum AuthFailure
{
    None = 0,
    MissingTimestamp = 1,
    ClockSkew = 2,
    BadSignature = 3
}

public readonly record struct ConnectionAuth(bool Ok, AuthFailure Failure, long SkewSeconds, string? Reason)
{
    public static ConnectionAuth Accepted => new(true, AuthFailure.None, 0, null);
}

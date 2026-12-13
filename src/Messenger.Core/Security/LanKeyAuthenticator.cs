using System.Security.Cryptography;
using System.Text;

namespace Messenger.Core.Security;

/// <summary>
/// Symmetric authentication for discovery packets and SignalR connections.
/// With no LAN key configured both sides are unauthenticated but still validated
/// structurally; with a key every packet and connection carries an HMAC.
/// </summary>
public sealed class LanKeyAuthenticator
{
    private readonly byte[]? _key;

    public LanKeyAuthenticator(string? lanKey)
    {
        if (!string.IsNullOrWhiteSpace(lanKey))
            _key = SHA256.HashData(Encoding.UTF8.GetBytes(lanKey));
    }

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

    public string BuildConnectionSignature(string nodeId, long unixSeconds) =>
        Sign($"connect\n{nodeId}\n{unixSeconds}");

    public bool VerifyConnectionSignature(string nodeId, long unixSeconds, string signature)
    {
        var skew = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unixSeconds);
        return skew <= 300 && Verify($"connect\n{nodeId}\n{unixSeconds}", signature);
    }

    public string BuildDownloadSignature(string nodeId, long unixSeconds) =>
        Sign($"download\n{nodeId}\n{unixSeconds}");

    public bool VerifyDownloadSignature(string nodeId, long unixSeconds, string signature)
    {
        var skew = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unixSeconds);
        return skew <= 300 && Verify($"download\n{nodeId}\n{unixSeconds}", signature);
    }
}

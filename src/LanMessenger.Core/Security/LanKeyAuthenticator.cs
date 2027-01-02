using System.Security.Cryptography;
using System.Text;

namespace LanMessenger.Core.Security;

/// <summary>
/// The LAN key: signs discovery packets, and gives <see cref="ConnectionCheck"/> its secret.
/// With no LAN key configured packets are unsigned but still validated structurally.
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

    /// <summary>The secret for the connection check, or null without a LAN key.</summary>
    internal byte[]? Key => _key;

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
}

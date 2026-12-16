using System.Security.Cryptography;
using System.Text;

namespace LanMessenger.Core.Presence;

/// <summary>
/// Signs a presence status on its own, separate from the canonical announcement text. Adding the
/// status to the canonical text would make an older version with a LAN key reject every packet, so
/// the status travels with its own signature bound to the node id and the announcement timestamp.
/// </summary>
public static class PresenceSigner
{
    /// <summary>
    /// The bytes the status signature covers: node id, timestamp, then the status name. Both sides
    /// build the same sequence from the fields the packet carries.
    /// </summary>
    public static byte[] Payload(string nodeId, long timestamp, string? status)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8))
        {
            w.Write("lans-status:v1:"u8.ToArray());
            w.Write(nodeId ?? "");
            w.Write(timestamp);
            w.Write(status ?? "");
        }

        return ms.ToArray();
    }

    public static string? Sign(string? lanKey, string nodeId, long timestamp, string? status)
    {
        if (string.IsNullOrEmpty(lanKey))
            return null;
        using var hmac = new HMACSHA256(System.Text.Encoding.UTF8.GetBytes(lanKey));
        return Convert.ToBase64String(hmac.ComputeHash(Payload(nodeId, timestamp, status)));
    }

    /// <summary>
    /// True when the status signature matches. A packet without a LAN key never has a status
    /// signature and is still accepted (the status then just counts as unsigned-but-Active-only
    /// downgrade: a missing or unknown status is Active).
    /// </summary>
    public static bool Verify(string? lanKey, string nodeId, long timestamp, string? status, string? signature)
    {
        if (string.IsNullOrEmpty(lanKey))
            return true;
        if (string.IsNullOrEmpty(signature))
            return false;
        var expected = Sign(lanKey, nodeId, timestamp, status);
        if (expected is null)
            return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Convert.FromBase64String(expected),
                Convert.FromBase64String(signature));
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

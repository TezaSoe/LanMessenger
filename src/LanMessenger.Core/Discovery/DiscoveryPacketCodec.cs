using System.Text.Json;
using LanMessenger.Core.Security;

namespace LanMessenger.Core.Discovery;

public sealed record DiscoveryAnnouncement
{
    public required string Type { get; init; }
    public required string NodeId { get; init; }
    public required string UserName { get; init; }
    public required string HostName { get; init; }
    public string GroupName { get; init; } = "";
    public string Os { get; init; } = "";
    public int HubPort { get; init; }
    public string AppVersion { get; init; } = "";
    public IReadOnlyList<string> Addresses { get; init; } = [];
    public long TimestampUnix { get; init; }
    public string Signature { get; init; } = "";

    /// <summary>
    /// Optional presence status wire name (null/unknown = Active). It is NOT part of the canonical
    /// signature text, so an older version with a LAN key still accepts the packet; it carries its
    /// own signature bound to the node id and the timestamp.
    /// </summary>
    public string? Status { get; init; }

    /// <summary>Signature over the status alone (see PresenceSigner); empty when there is no status.</summary>
    public string StatusSignature { get; init; } = "";
}

public static class DiscoveryPacketCodec
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static byte[] Encode(DiscoveryAnnouncement announcement, LanKeyAuthenticator auth)
    {
        var signature = auth.Sign(Canonical(announcement));
        var payload = announcement with { Signature = signature };
        return JsonSerializer.SerializeToUtf8Bytes(payload, Options);
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, LanKeyAuthenticator auth, out DiscoveryAnnouncement announcement)
    {
        announcement = null!;
        try
        {
            var parsed = JsonSerializer.Deserialize<DiscoveryAnnouncement>(data, Options);
            if (parsed is null ||
                string.IsNullOrWhiteSpace(parsed.NodeId) ||
                string.IsNullOrWhiteSpace(parsed.Type) ||
                parsed.HubPort is < 1 or > 65535)
                return false;

            if (!auth.Verify(Canonical(parsed), parsed.Signature))
                return false;

            // The status is signed on its own, bound to node id and timestamp. With a LAN key, a
            // wrong status signature drops the status (the announcement itself still passes).
            if (parsed.Status is not null &&
                !Presence.PresenceSigner.Verify(auth.LanKey, parsed.NodeId, parsed.TimestampUnix,
                    parsed.Status, parsed.StatusSignature))
                announcement = parsed with { Status = null, StatusSignature = "" };
            else
                announcement = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string Canonical(DiscoveryAnnouncement a) =>
        JsonSerializer.Serialize(new[]
        {
            a.Type,
            a.NodeId,
            a.UserName,
            a.HostName,
            a.GroupName,
            a.Os,
            a.HubPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            a.AppVersion,
            string.Join(",", a.Addresses.Order(StringComparer.Ordinal)),
            a.TimestampUnix.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });
}

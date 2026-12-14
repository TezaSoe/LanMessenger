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

            announcement = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Canonical(DiscoveryAnnouncement a) =>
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

using System.Text.Json;
using System.Text.Json.Serialization;

namespace LanMessenger.Core.Instance;

/// <summary>Commands a second launch can send to the instance that is already running.</summary>
public enum InstanceCommand
{
    Ping,
    Show,
    Shutdown
}

public sealed record InstanceRequest(
    [property: JsonPropertyName("command")] InstanceCommand Command,
    [property: JsonPropertyName("version")] string? Version = null);

public sealed record InstanceReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("version")] string? Version = null,
    [property: JsonPropertyName("message")] string? Message = null,
    [property: JsonPropertyName("processId")] int? ProcessId = null);

internal static class InstanceJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static InstanceRequest? ParseRequest(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize<InstanceRequest>(json, Options);

    public static byte[] SerializeRequest(InstanceRequest request) =>
        JsonSerializer.SerializeToUtf8Bytes(request, Options);

    public static byte[] SerializeReply(InstanceReply reply) =>
        JsonSerializer.SerializeToUtf8Bytes(reply, Options);

    public static InstanceReply? ParseReply(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize<InstanceReply>(json, Options);
}

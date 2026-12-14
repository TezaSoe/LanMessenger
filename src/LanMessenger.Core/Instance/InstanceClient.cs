namespace LanMessenger.Core.Instance;

/// <summary>Sends one command to the instance that is already running.</summary>
public static class InstanceClient
{
    public static async Task<InstanceReply?> SendAsync(
        string dataDirectory,
        InstanceCommand command,
        string? version = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        await using var stream = await InstanceChannel
            .ConnectAsync(dataDirectory, timeout ?? TimeSpan.FromSeconds(3), ct)
            .ConfigureAwait(false);
        if (stream is null)
            return null;

        try
        {
            await InstanceFrame.WriteAsync(stream, InstanceJson.SerializeRequest(new InstanceRequest(command, version)), ct)
                .ConfigureAwait(false);
            return await InstanceFrame.ReadReplyAsync(stream, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
    }
}

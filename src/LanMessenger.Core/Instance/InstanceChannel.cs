using System.IO.Pipes;
using System.Net.Sockets;

namespace LanMessenger.Core.Instance;

/// <summary>
/// Connects to the IPC channel of a running instance: a named pipe on Windows, a Unix domain
/// socket elsewhere. Returns null when nothing is listening.
/// </summary>
public static class InstanceChannel
{
    public static async Task<Stream?> ConnectAsync(string dataDirectory, TimeSpan timeout, CancellationToken ct)
    {
        var channel = InstanceEndpoints.Channel(dataDirectory);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var pipe = new NamedPipeClientStream(".", channel, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
                return pipe;
            }

            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(channel), cts.Token).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                                       or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>One newline-terminated JSON message per connection.</summary>
internal static class InstanceFrame
{
    private const int MaxBytes = 8 * 1024;

    public static async Task<InstanceRequest?> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var bytes = await ReadLineAsync(stream, ct).ConfigureAwait(false);
        return bytes is null ? null : InstanceJson.ParseRequest(bytes);
    }

    public static async Task<InstanceReply?> ReadReplyAsync(Stream stream, CancellationToken ct)
    {
        var bytes = await ReadLineAsync(stream, ct).ConfigureAwait(false);
        return bytes is null ? null : InstanceJson.ParseReply(bytes);
    }

    private static async Task<byte[]?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxBytes];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct).ConfigureAwait(false);
            if (n == 0)
                return null;
            read += n;
            var end = Array.IndexOf(buffer, (byte)'\n', 0, read);
            if (end >= 0)
                return buffer.AsSpan(0, end).ToArray();
        }
        return null;
    }

    public static async Task WriteAsync(Stream stream, byte[] payload, CancellationToken ct)
    {
        var frame = new byte[payload.Length + 1];
        payload.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}

using System.IO.Pipes;
using System.Net.Sockets;

namespace LanMessenger.Core.Instance;

/// <summary>
/// Listens for requests from a second launch and answers them through the supplied handler.
/// Start it only after this process holds the <see cref="InstanceLock"/>.
/// </summary>
public sealed class InstanceServer : IAsyncDisposable
{
    private readonly string _dataDirectory;
    private readonly Func<InstanceCommand, InstanceReply> _handler;
    private readonly CancellationTokenSource _cts = new();
    private Socket? _socket;
    private Task? _loop;
    private int _disposed;

    public InstanceServer(string dataDirectory, Func<InstanceCommand, InstanceReply> handler)
    {
        _dataDirectory = dataDirectory;
        _handler = handler;
    }

    /// <summary>Binds the channel and begins answering. A leftover socket file from a crash is replaced.</summary>
    public void Start()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_dataDirectory);
        }
        else
        {
            var path = InstanceEndpoints.Channel(_dataDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
                File.Delete(path);
            _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _socket.Bind(new UnixDomainSocketEndPoint(path));
            _socket.Listen(4);
        }

        _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    await ServePipeAsync(ct).ConfigureAwait(false);
                else
                {
                    var client = await _socket!.AcceptAsync(ct).ConfigureAwait(false);
                    _ = Task.Run(() => HandleAsync(new NetworkStream(client, ownsSocket: true), ct), ct);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested)
                    return;
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ServePipeAsync(CancellationToken ct)
    {
        var channel = InstanceEndpoints.Channel(_dataDirectory);
        await using var pipe = new NamedPipeServerStream(channel, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
        await HandleAsync(pipe, ct).ConfigureAwait(false);
    }

    private async Task HandleAsync(Stream stream, CancellationToken ct)
    {
        await using (stream)
        {
            try
            {
                var request = await InstanceFrame.ReadRequestAsync(stream, ct).ConfigureAwait(false);
                var reply = request is null
                    ? new InstanceReply(false, Message: "Malformed request")
                    : _handler(request.Command);
                await InstanceFrame.WriteAsync(stream, InstanceJson.SerializeReply(reply), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // The caller gave up; nothing to answer.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _cts.Cancel();
        _socket?.Dispose();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch
            {
                // Shutting down.
            }
        }
        _cts.Dispose();
    }
}

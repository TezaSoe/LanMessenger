using Microsoft.AspNetCore.SignalR.Client;

namespace LanMessenger.Core.Networking;

/// <summary>
/// One outbound hub connection. Abstracted so callers (and tests) can tell a live
/// connection from one that is connecting, reconnecting or already gone.
/// </summary>
public interface IPeerConnection : IAsyncDisposable
{
    HubConnectionState State { get; }

    Task StartAsync(CancellationToken ct = default);

    Task InvokeAsync(string method, object?[] args, CancellationToken ct = default);
}

/// <summary>Thin adapter over the SignalR client so the pool talks to an interface.</summary>
public sealed class SignalRPeerConnection : IPeerConnection
{
    private readonly HubConnection _connection;

    public SignalRPeerConnection(HubConnection connection) => _connection = connection;

    public HubConnectionState State => _connection.State;

    public Task StartAsync(CancellationToken ct = default) => _connection.StartAsync(ct);

    public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) =>
        _connection.InvokeCoreAsync(method, args, ct);

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}

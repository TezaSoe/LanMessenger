using Microsoft.AspNetCore.SignalR.Client;

namespace LanMessenger.Core.Networking;

/// <summary>
/// One outbound hub connection. Abstracted so callers (and tests) can tell a live
/// connection from one that is connecting, reconnecting or already gone.
/// </summary>
public interface IPeerConnection : IAsyncDisposable
{
    HubConnectionState State { get; }

    /// <summary>Raised once when the underlying hub connection closes cleanly — a hint that the peer may be gone.</summary>
    event EventHandler? Closed;

    Task StartAsync(CancellationToken ct = default);

    Task InvokeAsync(string method, object?[] args, CancellationToken ct = default);
}

/// <summary>Thin adapter over the SignalR client so the pool talks to an interface.</summary>
public sealed class SignalRPeerConnection : IPeerConnection
{
    private readonly HubConnection _connection;

    public SignalRPeerConnection(HubConnection connection)
    {
        _connection = connection;
        _connection.Closed += _ => { Closed?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; };
    }

    public HubConnectionState State => _connection.State;

    public event EventHandler? Closed;

    public Task StartAsync(CancellationToken ct = default) => _connection.StartAsync(ct);

    public Task InvokeAsync(string method, object?[] args, CancellationToken ct = default) =>
        _connection.InvokeCoreAsync(method, args, ct);

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}

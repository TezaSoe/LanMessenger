using System.Collections.Concurrent;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace LanMessenger.Core.Messaging;

/// <summary>A peer started or stopped writing to this user.</summary>
public sealed record PeerTyping(string NodeId, bool IsTyping);

/// <summary>
/// Tells one peer that the user is writing. It is only a hint: nothing is stored, nothing is retried,
/// and a failure is never shown. It must also never hold up a real message, so at most one notice per
/// peer is on its way, and a peer that cannot be reached is left alone for a while.
/// </summary>
public sealed class TypingNotifier(MessengerOptions options, PeerRegistry peers, HubConnectionPool connections,
    ILogger<TypingNotifier> logger)
{
    /// <summary>The hub method; peers before 1.2.0 do not have it.</summary>
    public const string HubMethod = "SetTyping";

    /// <summary>After a failed attempt no new connection is opened only to say "typing".</summary>
    internal static readonly TimeSpan ConnectPause = TimeSpan.FromSeconds(30);

    /// <summary>Short: a message to the same peer waits while a connection is being opened.</summary>
    internal static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    private sealed class PeerState
    {
        public bool? Pending;
        public bool Sending;
        public DateTimeOffset ConnectAgainUtc;
        /// <summary>The app version that answered "no such method"; asked again after an update.</summary>
        public string? UnsupportedVersion;
    }

    private readonly ConcurrentDictionary<string, PeerState> _states = new(StringComparer.Ordinal);

    /// <summary>Sends the newest state; one that was still waiting for the same peer is replaced.</summary>
    public async Task NotifyAsync(string nodeId, bool typing)
    {
        var state = _states.GetOrAdd(nodeId, _ => new PeerState());
        lock (state)
        {
            state.Pending = typing;
            if (state.Sending)
                return;
            state.Sending = true;
        }

        while (true)
        {
            bool next;
            lock (state)
            {
                if (state.Pending is not { } pending)
                {
                    state.Sending = false;
                    return;
                }
                next = pending;
                state.Pending = null;
            }
            await SendAsync(nodeId, state, next).ConfigureAwait(false);
        }
    }

    private async Task SendAsync(string nodeId, PeerState state, bool typing)
    {
        if (peers.Find(nodeId) is not { } peer || state.UnsupportedVersion == peer.AppVersion)
            return;
        var now = options.TimeProvider.GetUtcNow();
        if (!connections.IsConnected(nodeId) && now < state.ConnectAgainUtc)
            return;
        try
        {
            using var timeout = new CancellationTokenSource(SendTimeout, options.TimeProvider);
            var connection = await connections.GetAsync(peer, timeout.Token).ConfigureAwait(false);
            await connection.InvokeAsync(HubMethod, [typing], timeout.Token).ConfigureAwait(false);
        }
        catch (HubException)
        {
            // The connection works, the method is missing: an older version.
            state.UnsupportedVersion = peer.AppVersion;
        }
        catch (Exception ex)
        {
            state.ConnectAgainUtc = options.TimeProvider.GetUtcNow() + ConnectPause;
            logger.LogDebug(ex, "Typing notice to {NodeId} was not delivered", nodeId);
        }
    }
}

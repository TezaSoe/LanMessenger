using LanMessenger.Core.Messaging;

namespace LanMessenger.App.ViewModels;

/// <summary>"Alice is typing…": what this user sends while writing, and what is shown for the peers.</summary>
public partial class MainViewModel
{
    /// <summary>While the user keeps writing the peer is told again this often.</summary>
    internal static readonly TimeSpan TypingRepeat = TimeSpan.FromSeconds(3);

    /// <summary>Without a new notice the line goes away: the "stopped" one can get lost.</summary>
    internal static readonly TimeSpan TypingShown = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, ITimer> _typingTimers = new(StringComparer.Ordinal);
    private string? _typingTo;
    private DateTimeOffset _typingSentUtc;

    // ---- This user is writing --------------------------------------------------------------

    /// <summary>
    /// Runs only when the text really changes, so a click into the box or selecting text says nothing.
    /// With several recipients nobody is told: there is no single conversation the text belongs to.
    /// </summary>
    partial void OnComposeTextChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !_chat.Settings.ShowTyping || Recipients is not [var peer])
        {
            StopTyping();
            return;
        }

        if (_typingTo != peer.NodeId)
            StopTyping();
        else if (_clock.GetUtcNow() - _typingSentUtc < TypingRepeat)
            return;
        _typingTo = peer.NodeId;
        _typingSentUtc = _clock.GetUtcNow();
        _ = _chat.NotifyTypingAsync(peer.NodeId, true);
    }

    private void StopTyping()
    {
        if (_typingTo is not { } nodeId)
            return;
        _typingTo = null;
        _ = _chat.NotifyTypingAsync(nodeId, false);
    }

    /// <summary>The text now belongs to someone else, or to several: the first peer must not go on seeing it.</summary>
    private void StopTypingToOthers()
    {
        if (_typingTo is not null && (Recipients is not [var peer] || peer.NodeId != _typingTo))
            StopTyping();
    }

    // ---- A peer is writing -----------------------------------------------------------------

    public bool ShowTyping => SelectedPeer is { IsTyping: true };

    public string TypingText => SelectedPeer is { IsTyping: true } peer ? $"{peer.Name} is typing…" : "";

    private void OnPeerTyping(object? sender, PeerTyping typing) => OnUi(() =>
    {
        if (!typing.IsTyping || !_peerIndex.TryGetValue(typing.NodeId, out var peer) || !peer.IsOnline)
        {
            ClearTyping(typing.NodeId);
            return;
        }
        peer.IsTyping = true;
        if (_typingTimers.TryGetValue(typing.NodeId, out var running))
        {
            running.Change(TypingShown, Timeout.InfiniteTimeSpan);
            return;
        }
        ITimer? timer = null;
        timer = _clock.CreateTimer(_ => OnUi(() =>
        {
            // A newer timer, or none, belongs to this peer now.
            if (_typingTimers.TryGetValue(typing.NodeId, out var current) && ReferenceEquals(current, timer))
                ClearTyping(typing.NodeId);
        }), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _typingTimers[typing.NodeId] = timer;
        timer.Change(TypingShown, Timeout.InfiniteTimeSpan);
    });

    private void ClearTyping(string nodeId)
    {
        if (_typingTimers.Remove(nodeId, out var timer))
            timer.Dispose();
        if (_peerIndex.TryGetValue(nodeId, out var peer))
            peer.IsTyping = false;
    }

    private void NotifyTypingShown()
    {
        OnPropertyChanged(nameof(ShowTyping));
        OnPropertyChanged(nameof(TypingText));
    }

    private void DisposeTyping()
    {
        foreach (var timer in _typingTimers.Values)
            timer.Dispose();
        _typingTimers.Clear();
    }
}

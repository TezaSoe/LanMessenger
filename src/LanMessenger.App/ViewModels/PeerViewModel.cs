using CommunityToolkit.Mvvm.ComponentModel;
using LanMessenger.Core.Models;
using Presence = LanMessenger.Core.Presence;

namespace LanMessenger.App.ViewModels;

public partial class PeerViewModel : ObservableObject
{
    public PeerViewModel(PeerInfo peer, string? nickname = null)
    {
        Peer = peer;
        _nickname = nickname;
    }

    [ObservableProperty]
    private PeerInfo _peer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    [NotifyPropertyChangedFor(nameof(HasNickname))]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private string? _nickname;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    private int _unread;

    /// <summary>The peer's reported presence, shown as a dot after the name.</summary>
    public Presence.PresenceStatus Status => Peer.Status;

    public string StatusName => Peer.Status switch
    {
        Presence.PresenceStatus.Busy => "Busy",
        Presence.PresenceStatus.Idle => "Idle",
        _ => "Active"
    };

    public Avalonia.Media.IBrush StatusBrush => BrushFor(Peer.Status);

    private static readonly Avalonia.Media.IBrush Green = Dot("#22A550");
    private static readonly Avalonia.Media.IBrush Red = Dot("#E03E3E");
    private static readonly Avalonia.Media.IBrush Yellow = Dot("#F0B400");

    private static Avalonia.Media.IBrush Dot(string color) =>
        new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.Parse(color));

    /// <summary>The dot's colour everywhere in the window; clear on the light and the dark theme.</summary>
    internal static Avalonia.Media.IBrush BrushFor(Presence.PresenceStatus status) => status switch
    {
        Presence.PresenceStatus.Busy => Red,
        Presence.PresenceStatus.Idle => Yellow,
        _ => Green
    };

    public string NodeId => Peer.NodeId;

    /// <summary>The local nickname when there is one, otherwise the name the peer sent.</summary>
    public string Name => HasNickname ? Nickname! : Peer.UserName;

    /// <summary>The name the peer itself uses; it is never replaced by a nickname.</summary>
    public string RealName => Peer.UserName;
    public bool HasNickname => !string.IsNullOrEmpty(Nickname);
    public string HostName => Peer.HostName;
    public string Os => Peer.Os;

    /// <summary>The detail line keeps the real name visible when a nickname hides it.</summary>
    public string Detail => HasNickname
        ? $"{Peer.UserName} · {Peer.HostName} · {Peer.Os}"
        : $"{Peer.HostName} · {Peer.Os}";

    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();

    partial void OnPeerChanged(PeerInfo value)
    {
        OnPropertyChanged(nameof(NodeId));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(RealName));
        OnPropertyChanged(nameof(HostName));
        OnPropertyChanged(nameof(Os));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusName));
        OnPropertyChanged(nameof(StatusBrush));
    }
}

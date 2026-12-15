using CommunityToolkit.Mvvm.ComponentModel;
using LanMessenger.Core.Models;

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
    }
}

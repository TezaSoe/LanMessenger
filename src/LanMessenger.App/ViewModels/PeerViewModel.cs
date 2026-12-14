using CommunityToolkit.Mvvm.ComponentModel;
using LanMessenger.Core.Models;

namespace LanMessenger.App.ViewModels;

public partial class PeerViewModel : ObservableObject
{
    public PeerViewModel(PeerInfo peer) => Peer = peer;

    [ObservableProperty]
    private PeerInfo _peer;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    private int _unread;

    public string NodeId => Peer.NodeId;
    public string Name => Peer.UserName;
    public string HostName => Peer.HostName;
    public string Os => Peer.Os;
    public string Detail => $"{Peer.HostName} · {Peer.Os}";
    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();

    partial void OnPeerChanged(PeerInfo value)
    {
        OnPropertyChanged(nameof(NodeId));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(HostName));
        OnPropertyChanged(nameof(Os));
        OnPropertyChanged(nameof(Detail));
    }
}

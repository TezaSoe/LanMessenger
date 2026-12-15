using CommunityToolkit.Mvvm.ComponentModel;
using LanMessenger.Core;
using LanMessenger.Core.Discovery;
using LanMessenger.Core.Hosting;

namespace LanMessenger.App.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly IChatService _chat;

    public SettingsViewModel(IChatService chat, AppSettings settings)
    {
        _chat = chat;
        _userName = settings.UserName;
        _groupName = settings.GroupName;
        _hubPort = settings.HubPort;
        _discoveryPort = settings.DiscoveryPort;
        _downloadDirectory = settings.DownloadDirectory ?? "";
        _lanKey = settings.LanKey ?? "";
        _theme = settings.Theme;
        _enableBroadcast = settings.EnableBroadcast;
        _showMessagePopups = settings.ShowMessagePopups;
        _minimizeToTray = settings.MinimizeToTray;
        _checkForUpdates = settings.CheckForUpdates;
        _manualPeers = string.Join(Environment.NewLine, settings.ManualPeers);
    }

    public IReadOnlyList<string> Themes { get; } = ["System", "Light", "Dark"];

    [ObservableProperty] private string _userName;
    [ObservableProperty] private string _groupName;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualPeerHint), nameof(HasManualPeerHint))]
    private decimal _hubPort;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualPeerHint), nameof(HasManualPeerHint))]
    private decimal _discoveryPort;
    [ObservableProperty] private string _downloadDirectory;
    [ObservableProperty] private string _lanKey;
    [ObservableProperty] private string _theme;
    [ObservableProperty] private bool _enableBroadcast;
    [ObservableProperty] private bool _showMessagePopups;
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private bool _checkForUpdates;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualPeerHint), nameof(HasManualPeerHint))]
    private string _manualPeers;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusMessage = "";
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _portsChanged;

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool HasManualPeerHint => ManualPeerHint.Length > 0;

    public string ManualPeerHint => FirstPeerUsingTheMessagePort() is { } entry
        ? $"{entry}: this should be the discovery port (default {DefaultPorts.Discovery}), " +
          "not the message port. You can normally leave the port out."
        : "";

    private string? FirstPeerUsingTheMessagePort()
    {
        var hubPort = (int)HubPort;
        var discoveryPort = (int)DiscoveryPort;
        foreach (var line in ManualPeers.Split(['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!UdpDiscoveryService.TryParseEndpoint(line, out var endpoint) || endpoint.Port == 0)
                continue;
            if (endpoint.Port == discoveryPort)
                continue;
            if (endpoint.Port == hubPort || endpoint.Port == DefaultPorts.Hub || endpoint.Port == DefaultPorts.LegacyHub)
                return line;
        }

        return null;
    }

    public async Task<bool> SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(UserName))
            return Fail("Your name cannot be empty.");
        if (HubPort is < 1 or > 65535 || DiscoveryPort is < 1 or > 65535)
            return Fail("Ports must be between 1 and 65535.");
        if (HubPort == DiscoveryPort)
            return Fail("The message port and discovery port must differ.");

        var current = _chat.Settings;
        var updated = current.Clone();
        updated.UserName = UserName.Trim();
        updated.GroupName = GroupName.Trim();
        updated.HubPort = (int)HubPort;
        updated.DiscoveryPort = (int)DiscoveryPort;
        updated.DownloadDirectory = string.IsNullOrWhiteSpace(DownloadDirectory) ? null : DownloadDirectory.Trim();
        updated.LanKey = string.IsNullOrWhiteSpace(LanKey) ? null : LanKey;
        updated.Theme = Theme;
        updated.EnableBroadcast = EnableBroadcast;
        updated.ShowMessagePopups = ShowMessagePopups;
        updated.MinimizeToTray = MinimizeToTray;
        updated.CheckForUpdates = CheckForUpdates;
        updated.ManualPeers = ManualPeers
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct()
            .ToList();

        PortsChanged = updated.HubPort != current.HubPort ||
                       updated.DiscoveryPort != current.DiscoveryPort ||
                       updated.LanKey != current.LanKey ||
                       updated.EnableBroadcast != current.EnableBroadcast ||
                       updated.GroupName != current.GroupName;

        await _chat.SaveSettingsAsync(updated);
        HasError = false;
        StatusMessage = PortsChanged
            ? "Saved. Restart the app to apply port, group or LAN-key changes."
            : "Saved.";
        return true;
    }

    private bool Fail(string message)
    {
        HasError = true;
        StatusMessage = message;
        return false;
    }
}

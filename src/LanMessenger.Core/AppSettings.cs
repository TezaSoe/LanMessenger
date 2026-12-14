using System.Text.Json;

namespace LanMessenger.Core;

public sealed class AppSettings
{
    public string UserName { get; set; } = Environment.UserName;
    public string GroupName { get; set; } = "LanMessenger";
    public int HubPort { get; set; } = 2426;
    public int DiscoveryPort { get; set; } = 2425;
    public string? DownloadDirectory { get; set; }
    public string? LanKey { get; set; }
    public string Theme { get; set; } = "System";
    public bool EnableBroadcast { get; set; } = true;
    public bool ShowMessagePopups { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
    public List<string> ManualPeers { get; set; } = [];

    public AppSettings Clone() => new()
    {
        UserName = UserName,
        GroupName = GroupName,
        HubPort = HubPort,
        DiscoveryPort = DiscoveryPort,
        DownloadDirectory = DownloadDirectory,
        LanKey = LanKey,
        Theme = Theme,
        EnableBroadcast = EnableBroadcast,
        ShowMessagePopups = ShowMessagePopups,
        MinimizeToTray = MinimizeToTray,
        CheckForUpdates = CheckForUpdates,
        LastUpdateCheckUtc = LastUpdateCheckUtc,
        ManualPeers = [.. ManualPeers]
    };
}

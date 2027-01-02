using System.Text.Json;

namespace LanMessenger.Core;

public sealed class AppSettings
{
    /// <summary>Settings file format written by this build.</summary>
    public const int CurrentVersion = 2;

    public string UserName { get; set; } = Environment.UserName;
    public string GroupName { get; set; } = "LanMessenger";
    public int HubPort { get; set; } = DefaultPorts.Hub;
    public int DiscoveryPort { get; set; } = DefaultPorts.Discovery;

    /// <summary>
    /// Format of the file this object came from. Stays 0 when a file has no such field, which marks a
    /// v1.0.0 file that still needs the port migration; do not initialize it to <see cref="CurrentVersion"/>.
    /// </summary>
    public int SettingsVersion { get; set; }
    public string? DownloadDirectory { get; set; }
    public string? LanKey { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public LanMessenger.Core.Presence.PresenceMode PresenceMode { get; set; }
        = LanMessenger.Core.Presence.PresenceMode.Automatic;
    public string Theme { get; set; } = "System";
    public bool EnableBroadcast { get; set; } = true;
    public bool ShowMessagePopups { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    /// <summary>Tell the peer of a one-to-one conversation that this user is writing.</summary>
    public bool ShowTyping { get; set; } = true;
    /// <summary>The search and date rows under the conversation title are open; folded until the user opens them.</summary>
    public bool ShowSearchPanel { get; set; }
    /// <summary>Hours an unanswered offer stays open; 0 means no limit.</summary>
    public int OfferLifetimeHours { get; set; } = 24;
    public bool CheckForUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
    public List<string> ManualPeers { get; set; } = [];

    public AppSettings Clone() => new()
    {
        UserName = UserName,
        GroupName = GroupName,
        HubPort = HubPort,
        DiscoveryPort = DiscoveryPort,
        SettingsVersion = SettingsVersion,
        DownloadDirectory = DownloadDirectory,
        LanKey = LanKey,
        PresenceMode = PresenceMode,
        Theme = Theme,
        EnableBroadcast = EnableBroadcast,
        ShowMessagePopups = ShowMessagePopups,
        MinimizeToTray = MinimizeToTray,
        ShowTyping = ShowTyping,
        ShowSearchPanel = ShowSearchPanel,
        OfferLifetimeHours = OfferLifetimeHours,
        CheckForUpdates = CheckForUpdates,
        LastUpdateCheckUtc = LastUpdateCheckUtc,
        ManualPeers = [.. ManualPeers]
    };
}

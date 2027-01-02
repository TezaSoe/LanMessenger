namespace LanMessenger.Core;

public sealed class MessengerOptions
{
    public string UserName { get; set; } = Environment.UserName;
    public string GroupName { get; set; } = "LanMessenger";
    public int HubPort { get; set; } = DefaultPorts.Hub;
    public int DiscoveryPort { get; set; } = DefaultPorts.Discovery;
    public string DataDirectory { get; set; } = DefaultDataDirectory();
    public string DownloadDirectory { get; set; } = DefaultDownloadDirectory();
    public string? LanKey { get; set; }
    public string AppVersion { get; set; } = "0.0.0";
    public bool EnableBroadcast { get; set; } = true;
    public bool ShowMessagePopups { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>
    /// How the user picks their presence: Automatic (Active, Idle after five minutes without
    /// computer input) or a fixed status that never gets overridden.
    /// </summary>
    public Presence.PresenceMode PresenceMode { get; set; } = Presence.PresenceMode.Automatic;

    /// <summary>Idle after this long without keyboard or mouse input on the whole computer.</summary>
    public TimeSpan IdleAfter { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Where idle time comes from; tests supply a fake. Null means unavailable, so Active.</summary>
    public Presence.IIdleTimeSource? IdleTimeSource { get; set; }

    /// <summary>
    /// Tells when the computer is switched to another user account, which then needs the ports. Null
    /// (the default) never goes offline for that.
    /// </summary>
    public Session.ISessionSource? SessionSource { get; set; }

    /// <summary>How long a start waits for a message port that is in use before it fails.</summary>
    public TimeSpan HubPortWait { get; set; } = TimeSpan.Zero;

    /// <summary>Extra hosts probed by discovery (used for manual peers and tests).</summary>
    public List<string> UnicastTargets { get; } = [];

    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan PeerTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan OfferLifetime { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan OutboxRetryInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a connection attempt to a peer may take before it is abandoned as unreachable.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a file download may receive no data before it fails with "Sender did not respond".</summary>
    public TimeSpan TransferStallTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often a running download reports its progress; tests need a report at the first bytes.</summary>
    public TimeSpan ProgressInterval { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How long the farewell broadcast may take while quitting; quitting must not hang.</summary>
    public TimeSpan ByeTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound for stopping the hub host while quitting.</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Clock behind heartbeats, peer expiry, offer expiry and outbox retries; tests supply a fake.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static string DefaultDataDirectory()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(root, "LanMessenger");
    }

    /// <summary>Received files go here unless settings say otherwise; named after the app data folder.</summary>
    public static string DefaultDownloadDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LanMessenger");
}

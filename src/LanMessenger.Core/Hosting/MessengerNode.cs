using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Diagnostics;
using LanMessenger.Core.Discovery;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Messaging;
using LanMessenger.Core.Models;
using LanMessenger.Core.Networking;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Security;
using LanMessenger.Core.Storage;
using LanMessenger.Core.Transfers;

namespace LanMessenger.Core.Hosting;

public sealed partial class MessengerNode : IAsyncDisposable, IChatService
{
    private readonly WebApplication _app;
    private readonly ITransferStore? _transferStore;
    private readonly TypingNotifier _typing;
    private readonly IdentityKey _identityKey;
    private bool _stopped;

    private MessengerNode(WebApplication app, WebApplication hubHost, MessengerOptions options, PeerInfo self,
        PeerRegistry peers, NodeEvents events, HubConnectionPool connections,
        LanKeyAuthenticator authenticator, ISettingsStore settingsStore, AppSettings settings,
        MessageService messaging, FileTransferService transfers, UdpDiscoveryService discovery,
        TypingNotifier typing, SecureConnector connector, IdentityKey identityKey, ITransferStore? transferStore = null)
    {
        _app = app;
        _hubHost = hubHost;
        _typing = typing;
        Connector = connector;
        _identityKey = identityKey;
        Options = options;
        Self = self;
        Peers = peers;
        Events = events;
        Connections = connections;
        Authenticator = authenticator;
        SettingsStore = settingsStore;
        Settings = settings;
        Messaging = messaging;
        Transfers = transfers;
        Discovery = discovery;
        _transferStore = transferStore;

        peers.Changed += (_, change) => PeerChanged?.Invoke(this, change);
        messaging.MessageReceived += (_, message) => MessageReceived?.Invoke(this, message);
        messaging.MessageStateChanged += (_, change) => MessageStateChanged?.Invoke(this, change);
        events.TypingReceived += (_, typed) => PeerTypingChanged?.Invoke(this, typed);
        transfers.OfferReceived += (_, offer) => FileOfferReceived?.Invoke(this, offer);
        transfers.ProgressChanged += (_, progress) => TransferProgressChanged?.Invoke(this, progress);

        // A cleanly closed hub connection is a hint the peer quit without a BYE (or the BYE was
        // lost): ask discovery to re-check it instead of waiting out the heartbeat expiry. The peer
        // is only removed once a re-check confirms it is gone.
        connections.PeerConnectionClosed += async nodeId =>
        {
            var peer = peers.Find(nodeId);
            if (peer is null)
                return;
            await Discovery.ReCheckAsync(peer).ConfigureAwait(false);
        };
    }

    public MessengerOptions Options { get; }
    public PeerInfo Self { get; private set; }
    public PeerRegistry Peers { get; }
    public NodeEvents Events { get; }
    public HubConnectionPool Connections { get; }
    public LanKeyAuthenticator Authenticator { get; }
    public SecureConnector Connector { get; }
    public ISettingsStore SettingsStore { get; }
    public AppSettings Settings { get; private set; }
    public MessageService Messaging { get; }
    public FileTransferService Transfers { get; }
    public UdpDiscoveryService Discovery { get; }

    public event EventHandler<PeerChange>? PeerChanged;
    public event EventHandler<ChatMessage>? MessageReceived;
    public event EventHandler<MessageStateChanged>? MessageStateChanged;
    public event EventHandler<FileOfferDto>? FileOfferReceived;
    public event EventHandler<TransferProgress>? TransferProgressChanged;
    public event EventHandler<PeerTyping>? PeerTypingChanged;

    public static async Task<MessengerNode> CreateAsync(
        MessengerOptions options,
        ISettingsStore? settingsStore = null,
        IMessageStore? messageStore = null,
        CancellationToken ct = default)
    {
        PrivateFiles.ProtectDirectory(options.DataDirectory);
        Directory.CreateDirectory(options.DownloadDirectory);

        var identity = NodeIdentity.LoadOrCreate(options.DataDirectory);
        var identityKey = IdentityKey.LoadOrCreate(options.DataDirectory);
        try
        {
            return await CreateAsync(options, identity, identityKey, settingsStore, messageStore, ct).ConfigureAwait(false);
        }
        catch
        {
            identityKey.Dispose();
            throw;
        }
    }

    private static async Task<MessengerNode> CreateAsync(MessengerOptions options, NodeIdentity identity,
        IdentityKey identityKey, ISettingsStore? settingsStore, IMessageStore? messageStore, CancellationToken ct)
    {
        var peerKeys = PeerKeyStore.Load(options.DataDirectory, options.TimeProvider);
        ISettingsStore store = settingsStore ?? new JsonSettingsStore(options.DataDirectory);
        var stored = await store.LoadAsync(ct).ConfigureAwait(false);
        stored.UserName = options.UserName;
        stored.GroupName = options.GroupName;
        stored.HubPort = options.HubPort;
        stored.DiscoveryPort = options.DiscoveryPort;
        stored.LanKey = options.LanKey;
        stored.DownloadDirectory ??= options.DownloadDirectory;
        options.PresenceMode = stored.PresenceMode;

        var authenticator = new LanKeyAuthenticator(options.LanKey);
        var events = new NodeEvents();
        var self = new PeerInfo
        {
            NodeId = identity.NodeId,
            UserName = options.UserName,
            HostName = PlatformInfo.HostName,
            GroupName = options.GroupName,
            Os = PlatformInfo.OsName,
            HubPort = options.HubPort,
            AppVersion = options.AppVersion,
            Addresses = NetworkAddresses.LocalIPv4(),
            LastSeenUtc = options.TimeProvider.GetUtcNow()
        };
        var peers = new PeerRegistry { Self = self };
        var connector = new SecureConnector(identity, identityKey, peerKeys, authenticator, peers, options);

        var builder = WebApplication.CreateSlimBuilder(HostOptions(options));

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        // The outbox query runs every 10 s; SQL and request tracing would bury our own events.
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddProvider(new FileLoggerProvider(options.LogDirectory));

        ConfigureHub(builder, options, connector);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(identity);
        builder.Services.AddSingleton(authenticator);
        builder.Services.AddSingleton(connector);
        builder.Services.AddSingleton(events);
        builder.Services.AddSingleton(peers);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(stored);

        var databasePath = Path.Combine(options.DataDirectory, LocalStoreNotice.FileName);
        builder.Services.AddDbContextFactory<MessengerDbContext>(db =>
            db.UseSqlite($"Data Source={databasePath}"));
        if (messageStore is null)
            builder.Services.AddSingleton<IMessageStore, EfMessageStore>();
        else
            builder.Services.AddSingleton(messageStore);
        builder.Services.AddSingleton<ITransferStore, EfTransferStore>();
        builder.Services.AddSingleton<HubConnectionPool>();
        builder.Services.AddSingleton<MessageService>();
        builder.Services.AddSingleton<TypingNotifier>();
        builder.Services.AddSingleton<FileTransferService>();
        builder.Services.AddSingleton<UdpDiscoveryService>();

        var app = builder.Build();

        if (LocalStoreNotice.DescribeIfLegacyPresent(options.DataDirectory) is { } legacyNotice)
            app.Logger.LogInformation("{LegacyStoreNotice}", legacyNotice);

        var factory = app.Services.GetRequiredService<IDbContextFactory<MessengerDbContext>>();

        // A migration that adds tables or columns is the one step that could make an old build fail
        // on its own database, so a copy is taken first — with SQLite's own VACUUM INTO, which gives
        // a consistent snapshot. An empty database (first start) has nothing to lose.
        if (await DatabaseBackups.BackUpBeforeMigrationAsync(factory, options.DataDirectory,
                DatabaseBackups.BackupBeforePersistTransferOffers, ct).ConfigureAwait(false) is { } backupProblem)
            app.Logger.LogWarning("Backup before the PersistTransferOffers migration failed: {Reason}", backupProblem);

        await using (var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        }

        // Open offers go back into memory before the web host starts, so no request or answer from a
        // peer can arrive at a hub that does not yet know the transfer.
        var transferStore = app.Services.GetService<ITransferStore>();
        if (transferStore is not null)
            await app.Services.GetRequiredService<FileTransferService>()
                .RestoreAsync(transferStore, ct).ConfigureAwait(false);

        MapHub(app, identity, options);
        var hubHost = await StartFirstHostAsync(app, options, ct).ConfigureAwait(false);

        var pool = app.Services.GetRequiredService<HubConnectionPool>();
        var messaging = app.Services.GetRequiredService<MessageService>();
        var transfers = app.Services.GetRequiredService<FileTransferService>();
        var discovery = app.Services.GetRequiredService<UdpDiscoveryService>();
        var node = new MessengerNode(app, hubHost, options, self, peers, events, pool, authenticator,
            store, stored, messaging, transfers, discovery,
            app.Services.GetRequiredService<TypingNotifier>(), connector, identityKey,
            app.Services.GetService<ITransferStore>());

        messaging.Start();
        transfers.Start();
        peers.Changed += (_, change) =>
        {
            if (change.Removed)
                _ = pool.DropAsync(change.Peer.NodeId);
        };

        await discovery.StartAsync(ct).ConfigureAwait(false);
        await node.SetPresenceModeAsync(options.PresenceMode, saveSettings: false, ct).ConfigureAwait(false);
        node.StartPresenceWatcher();
        node.StartSessionWatcher();
        return node;
    }

    public async Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text,
        CancellationToken ct = default, DateTimeOffset? sentUtc = null) =>
        await Messaging.SendTextAsync(peerNodeIds, text, ct, sentUtc).ConfigureAwait(false);

    public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, CancellationToken ct = default) =>
        Messaging.GetConversationAsync(peerNodeId, ct);

    public Task<IReadOnlyList<ChatMessage>> GetConversationPageAsync(string peerNodeId, DateTimeOffset before, int limit,
        CancellationToken ct = default) =>
        Messaging.GetConversationPageAsync(peerNodeId, before, limit, ct);

    public Task<IReadOnlyList<ChatMessage>> SearchMessagesAsync(string query, string? peerNodeId = null, int limit = 200,
        CancellationToken ct = default) =>
        Messaging.SearchMessagesAsync(query, peerNodeId, limit, ct);

    public Task<IReadOnlyList<ChatMessage>> GetConversationRangeAsync(string peerNodeId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default) =>
        Messaging.GetConversationRangeAsync(peerNodeId, from, to, ct);

    public async Task<IReadOnlyList<HistoryPeer>> GetHistoryPeersAsync(CancellationToken ct = default)
    {
        var peers = (await Messaging.GetPeersAsync(ct).ConfigureAwait(false)).ToList();
        if (_transferStore is not null)
            peers.AddRange(await _transferStore.GetPeersAsync(ct).ConfigureAwait(false));
        // One entry per peer: the name of its newest message or transfer that has one.
        return peers
            .Where(p => p.NodeId.Length > 0 && p.NodeId != Self.NodeId)
            .GroupBy(p => p.NodeId, StringComparer.Ordinal)
            .Select(g => new HistoryPeer(g.Key,
                g.OrderByDescending(p => p.LastUtc).Select(p => p.Name).FirstOrDefault(n => n.Length > 0) ?? "",
                g.Max(p => p.LastUtc)))
            .ToList();
    }

    /// <summary>Persisted transfers for a peer's timeline, oldest first.</summary>
    public async Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId, CancellationToken ct = default)
    {
        if (_transferStore is null)
            return [];
        return await _transferStore.GetForPeerAsync(peerNodeId, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Whether the transfer service holds the transfer in memory this session.</summary>
    public bool IsTransferHeld(Guid transferId) => Transfers.IsHeld(transferId);

    /// <summary>Persisted transfers inside a UTC range, oldest first (the date-range filter).</summary>
    public async Task<IReadOnlyList<TransferRecord>> GetTransferRangeAsync(string peerNodeId, DateTimeOffset fromUtc,
        DateTimeOffset toUtcExclusive, CancellationToken ct = default)
    {
        if (_transferStore is null)
            return [];
        return await _transferStore.GetForPeerRangeAsync(peerNodeId, fromUtc.ToUnixTimeMilliseconds(),
            toUtcExclusive.ToUnixTimeMilliseconds(), ct).ConfigureAwait(false);
    }

    public Task NotifyTypingAsync(string peerNodeId, bool typing) => _typing.NotifyAsync(peerNodeId, typing);

    public Task RetryPendingAsync(CancellationToken ct = default) => Messaging.RetryPendingAsync(ct);

    public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) =>
        Messaging.RetryMessageAsync(messageId, ct);

    public Task RefreshPeersAsync(CancellationToken ct = default) => Discovery.SendAsync("hello", null, ct);

    public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default) =>
        Messaging.MarkIncomingReadAsync(peerNodeId, ct);

    public async Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds,
        IEnumerable<string> paths, CancellationToken ct = default, DateTimeOffset? createdUtc = null,
        Action<string>? onMissingSource = null)
    {
        var pathList = paths.ToList();
        var offers = new List<FileOfferDto>();
        // Several recipients see the same offer; the user hears about a missing file once.
        var reported = new HashSet<string>(StringComparer.Ordinal);
        Action<string>? missing = onMissingSource is null
            ? null
            : name =>
            {
                if (reported.Add(name))
                    onMissingSource(name);
            };
        foreach (var peerId in peerNodeIds.Distinct(StringComparer.Ordinal))
        {
            if (Peers.Find(peerId) is not { } peer)
                continue;
            if (await Transfers.SendFilesAsync(peer, pathList, ct, createdUtc, missing).ConfigureAwait(false)
                is { } offer)
                offers.Add(offer);
        }
        return offers;
    }

    /// <summary>Paths that saved transfer cards point at; the startup cleanup keeps matching pasted PNGs.</summary>
    public Task<IReadOnlyList<string>> GetSavedPathsAsync(CancellationToken ct = default) =>
        _transferStore is null ? Task.FromResult<IReadOnlyList<string>>([]) : _transferStore.GetSavedPathsAsync(ct);

    public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) =>
        Transfers.AcceptAsync(transferId, ct: ct);

    public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) =>
        Transfers.RejectAsync(transferId, ct);

    public Task SetPresenceModeAsync(Presence.PresenceMode mode, CancellationToken ct = default) =>
        SetPresenceModeAsync(mode, saveSettings: true, ct);

    public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) =>
        Transfers.ResumeAsync(transferId, ct);

    public Task<Transfers.TransferStartOutcome> TryAcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) =>
        Transfers.AcceptAsync(transferId, ct: ct);

    public Task<Transfers.TransferStartOutcome> TryResumeTransferAsync(Guid transferId, CancellationToken ct = default) =>
        Transfers.ResumeAsync(transferId, ct);

    public void CancelTransfer(Guid transferId) => Transfers.Cancel(transferId);

    public Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default) =>
        Transfers.CancelOutgoingAsync(transferId, ct);

    public async Task<bool> RetryFileOfferAsync(Guid transferId, CancellationToken ct = default) =>
        await Transfers.RetryOfferAsync(transferId, ct).ConfigureAwait(false) is not null;

    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        await SettingsStore.SaveAsync(settings, ct).ConfigureAwait(false);
        Settings = settings;
        Options.UserName = settings.UserName;
        Options.GroupName = settings.GroupName;
        Options.DownloadDirectory = settings.DownloadDirectory ?? Options.DownloadDirectory;
        Options.ShowMessagePopups = settings.ShowMessagePopups;
        Options.MinimizeToTray = settings.MinimizeToTray;
        Options.OfferLifetime = settings.OfferLifetimeHours <= 0
            ? Timeout.InfiniteTimeSpan
            : TimeSpan.FromHours(settings.OfferLifetimeHours);
        await SetPresenceModeAsync(settings.PresenceMode, saveSettings: false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets how the user's own presence is picked: Automatic (Active, Idle after the configured time
    /// without computer input) or a fixed status that is never overridden. Saves and announces the
    /// change at once, without a restart.
    /// </summary>
    public async Task SetPresenceModeAsync(Presence.PresenceMode mode, bool saveSettings,
        CancellationToken ct = default)
    {
        Options.PresenceMode = mode;
        _presenceOverride = mode switch
        {
            Presence.PresenceMode.Active => Presence.PresenceStatus.Active,
            Presence.PresenceMode.Busy => Presence.PresenceStatus.Busy,
            Presence.PresenceMode.Idle => Presence.PresenceStatus.Idle,
            _ => null
        };
        ApplyPresence();
        if (saveSettings)
        {
            Settings.PresenceMode = mode;
            await SettingsStore.SaveAsync(Settings, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The presence the user picked in the UI; tests can read it back.</summary>
    public Presence.PresenceMode PresenceMode => Options.PresenceMode;

    /// <summary>Recomputes the announced status from the mode and, for Automatic, the idle time.</summary>
    private void ApplyPresence()
    {
        lock (_presenceGate)
        {
            double? idle = null;
            try { idle = Options.IdleTimeSource?.GetSecondsSinceLastInput(); }
            catch { /* no idle time from this system: stay Active, and never stop the start */ }
            var automatic = idle is double seconds && seconds >= Options.IdleAfter.TotalSeconds
                ? Presence.PresenceStatus.Idle
                : Presence.PresenceStatus.Active;
            // Automatic: Active, and Idle after the configured time without input. Where the idle
            // time is not available (Linux without GNOME, or an OS error) the node stays Active. A manual status
            // never reaches this branch, so it is never overridden.
            var status = _presenceOverride ?? automatic;

            if (Discovery.SelfStatus == status)
                return;
            Self = Self with { Status = status };
            Discovery.SelfStatus = status;
            try { SelfStatusChanged?.Invoke(this, EventArgs.Empty); }
            catch { /* a UI listener must not break presence */ }
        }
    }

    public event EventHandler? SelfStatusChanged;

    private readonly Lock _presenceGate = new();
    private Presence.PresenceStatus? _presenceOverride;
    private ITimer? _presenceTimer;

    private void StartPresenceWatcher()
    {
        // Recompute more often than the idle threshold so a return to Active is seen within a few
        // seconds of new input, and so going Idle does not wait for the next heartbeat.
        _presenceTimer = Options.TimeProvider.CreateTimer(_ =>
        {
            try { ApplyPresence(); }
            catch { /* status is only information; a failed recompute keeps the last one */ }
        }, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    public async Task StopAsync()
    {
        if (_stopped)
            return;
        _stopped = true;
        _presenceTimer?.Dispose();

        // Deterministic quit: discovery first (timers stopped, one bounded BYE), then the message
        // and transfer services, then the hub host. Each step is logged so a slow or racing quit
        // can be read back from the log file with timestamps.
        var log = _app.Logger;
        log.LogInformation("Shutdown: node stopping");
        try
        {
            await StopSessionWatcherAsync().ConfigureAwait(false);
            await Discovery.StopAsync().ConfigureAwait(false);
            log.LogInformation("Shutdown: discovery stopped");

            await Messaging.DisposeAsync().ConfigureAwait(false);
            await Transfers.DisposeAsync().ConfigureAwait(false);
            await Connections.DisposeAsync().ConfigureAwait(false);
            log.LogInformation("Shutdown: messaging, transfers and connections stopped");

            using var timeout = new CancellationTokenSource(Options.ShutdownTimeout);
            try
            {
                // While away the host is stopped already.
                if (!IsAway)
                    await _hubHost.StopAsync(timeout.Token).ConfigureAwait(false);
                log.LogInformation("Shutdown: hub host stopped");
            }
            catch (OperationCanceledException)
            {
                log.LogWarning("Shutdown: hub host stop timed out after {Timeout}", Options.ShutdownTimeout);
            }

            log.LogInformation("Shutdown: node stopped");
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Shutdown: node stop failed");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        if (!ReferenceEquals(_hubHost, _app))
            await _hubHost.DisposeAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _identityKey.Dispose();
    }
}

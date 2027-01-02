using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Microsoft.Extensions.Logging;
using LanMessenger.App.Services;
using LanMessenger.Core.Presence;
using LanMessenger.Core.Session;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Diagnostics;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Instance;
using LanMessenger.Core.Startup;
using LanMessenger.Core.Storage;

namespace LanMessenger.App;

public partial class App : Application
{
    private MessengerNode? _node;
    private InstanceLock? _instanceLock;
    private InstanceServer? _instanceServer;
    private FileLoggerProvider? _activationLog;
    private ILogger? _activationLogger;
    private IDisposable? _activationSubscription;
    private IStartupRegistrar? _startupRegistrar;
    private bool _trayAvailable;
    private TrayIcon? _tray;
    private MessagePopupWindow? _popup;
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    private Task? _shutdownTask;

    /// <summary>Test seam: what the Exit command does to close the lifetime instead of the real desktop.</summary>
    internal Action? ExitActionOverride { get; set; }

    /// <summary>Test seam: replaces the node/discovery teardown so the test can observe the sequence.</summary>
    internal Func<Task>? ShutdownWorkOverride { get; set; }

    internal Task? ShutdownTask => _shutdownTask;
    internal bool ShutdownComplete => _shutdownComplete;

    /// <summary>The whole exit must stay short: the BYE burst plus a stopped hub, never a hang.</summary>
    private static readonly TimeSpan ShutdownGracePeriod = TimeSpan.FromSeconds(5);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The main window is created only once the single-instance guard has decided that
            // this launch may start, so a second launch shows just the "already running" dialog.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = InitializeAsync(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        int? hubPort = null;
        MainWindow? window = null;
        try
        {
            var dataDirectory = MessengerOptions.DefaultDataDirectory();
            var store = new JsonSettingsStore(dataDirectory);
            var settings = await store.LoadAsync();
            settings.DownloadDirectory ??= MessengerOptions.DefaultDownloadDirectory();
            hubPort = settings.HubPort;

            ApplyTheme(settings.Theme);
            _startupRegistrar = StartupRegistrars.CreateDefault();
            RefreshStartupEntry(_startupRegistrar);
            var background = desktop.Args?.Contains("--background", StringComparer.Ordinal) == true;
            var options = new MessengerOptions
            {
                UserName = string.IsNullOrWhiteSpace(settings.UserName) ? Environment.UserName : settings.UserName,
                GroupName = settings.GroupName,
                HubPort = settings.HubPort,
                DiscoveryPort = settings.DiscoveryPort,
                DataDirectory = dataDirectory,
                DownloadDirectory = settings.DownloadDirectory,
                LanKey = settings.LanKey,
                EnableBroadcast = settings.EnableBroadcast,
                ShowMessagePopups = settings.ShowMessagePopups,
                MinimizeToTray = settings.MinimizeToTray,
                PresenceMode = settings.PresenceMode,
                IdleTimeSource = new SystemIdleTimeSource(),
                SessionSource = new SystemSessionSource(),
                // After a user switch the app of the other account needs a few seconds to close the port.
                HubPortWait = TimeSpan.FromSeconds(15),
                OfferLifetime = settings.OfferLifetimeHours <= 0
                    ? Timeout.InfiniteTimeSpan
                    : TimeSpan.FromHours(settings.OfferLifetimeHours),
                AppVersion = AppInfo.Version
            };
            options.UnicastTargets.AddRange(settings.ManualPeers);

            var guard = await InstanceGuard.AcquireAsync(dataDirectory, AppVersion(),
                background ? QuietAlreadyRunningAsync : AskRunningInstanceAsync, settings.HubPort);
            if (!guard.ShouldStart)
            {
                if (!background && !string.IsNullOrEmpty(guard.Message))
                    ShowStartupError(desktop, new InvalidOperationException(guard.Message), settings.HubPort);
                desktop.Shutdown();
                return;
            }

            _instanceLock = guard.Lock;
            window = new MainWindow(_startupRegistrar);
            _instanceServer = new InstanceServer(dataDirectory,
                command => HandleInstanceCommand(command, window, desktop));
            _instanceServer.Start();

            var node = await MessengerNode.CreateAsync(options, store);
            _node = node;

            var nicknames = new JsonNicknameStore(dataDirectory);
            try
            {
                await nicknames.LoadAsync();
            }
            catch (Exception)
            {
                // Nicknames are cosmetic; a bad file must not stop the app from starting.
            }

            var knownPeers = new JsonKnownPeerStore(dataDirectory);
            await knownPeers.LoadAsync();

            var viewModel = new MainViewModel(node, settings, logger: _activationLogger, nicknames: nicknames,
                dataFolder: dataDirectory, knownPeers: knownPeers);
            AttachPopup(window, viewModel);

            node.Transfers.ConflictResolver = async (request, ct) =>
                await Avalonia.Threading.Dispatcher.UIThread
                    .InvokeAsync(() => window.AskNameConflictAsync(request))
                    .ConfigureAwait(false);

            window.DataContext = viewModel;
            window.AttachViewModel(viewModel);
            SetupTray(window, desktop, settings.MinimizeToTray);
            AttachActivationHandling(window);
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (background && _trayAvailable)
            {
                // Started at login into the tray: keep the window unshown until the user asks for it.
            }
            else if (background)
            {
                // No tray on this desktop, so start minimized instead of popping over the desktop.
                window.WindowState = WindowState.Minimized;
                window.Show();
            }
            else
            {
                window.Show();
            }

            // Fire-and-forget: a slow or offline GitHub must never hold up the window.
            _ = CheckForUpdatesAtStartupAsync(store, settings, viewModel);

            // Also fire-and-forget: old clipboard images are only housekeeping.
            _ = CleanPastedImagesAsync(node, dataDirectory);

            // Quitting must finish before the Avalonia/NSApplication lifetime ends: an async void
            // Exit handler can be cut off mid-teardown by process exit, which leaves timers and
            // sockets touching the network while macOS tears the app down.
            desktop.ShutdownRequested += (_, e) =>
            {
                if (_shutdownComplete)
                    return;
                e.Cancel = true;
                RequestShutdown(() => desktop.Shutdown());
            };
            desktop.Exit += (_, _) =>
            {
                viewModel.Dispose();
                _activationLog?.Dispose();
                _activationLog = null;
            };

            await viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            if (_instanceServer is not null)
            {
                await _instanceServer.DisposeAsync();
                _instanceServer = null;
            }
            _instanceLock?.Dispose();
            _instanceLock = null;
            ShowStartupError(desktop, ex, hubPort, window);
        }
    }

    /// <summary>
    /// Every explicit exit (menu Exit, tray Quit, ⌘Q, the IPC Shutdown command, an OS shutdown request)
    /// comes through here. Avalonia's <c>Shutdown()</c> force-closes the lifetime without raising
    /// <c>ShutdownRequested</c>, which is why the BYE burst and hub stop never used to run.
    /// </summary>
    private void RequestShutdown(Action closeLifetime)
    {
        if (_shutdownComplete)
        {
            closeLifetime();
            return;
        }

        _shutdownTask ??= ShutdownAsync(closeLifetime);
    }

    /// <summary>
    /// One ordered, bounded teardown: detach activation, stop discovery (timers, then the BYE burst),
    /// dispose the hub/host, then release the IPC server and the lock. Only then is the lifetime
    /// allowed to close, so no timer or socket is left running during process exit.
    /// </summary>
    private async Task ShutdownAsync(Action closeLifetime)
    {
        if (_shutdownStarted)
            return;
        _shutdownStarted = true;
        var log = _activationLogger;
        log?.LogInformation("Shutdown: requested; starting the graceful exit sequence.");

        if (_tray is not null)
            _tray.IsVisible = false;
        _tray = null;

        var work = ShutdownWorkOverride is { } custom
            ? custom()
            : RunShutdownStepsAsync(log);

        // A shutdown step that never returns must not leave the app impossible to quit.
        var finished = await Task.WhenAny(work, Task.Delay(ShutdownGracePeriod)).ConfigureAwait(false);
        if (finished != work)
        {
            log?.LogWarning("Shutdown: still running after {Seconds:0} s; closing the lifetime anyway.",
                ShutdownGracePeriod.TotalSeconds);
        }
        else if (work.IsFaulted)
        {
            log?.LogError(work.Exception, "Shutdown: failed; closing the lifetime anyway.");
        }

        log?.LogInformation("Shutdown: complete; closing the application lifetime.");
        _shutdownComplete = true;

        // Flush and close the file logger here: the process ends right after the lifetime closes, and
        // the Exit handler alone was too late for buffered lines.
        _activationLog?.Dispose();
        _activationLog = null;

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            closeLifetime();
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(closeLifetime);
    }

    private async Task RunShutdownStepsAsync(ILogger? log)
    {
        _activationSubscription?.Dispose();
        _activationSubscription = null;
        log?.LogInformation("Shutdown: activation and reopen handling detached.");

        if (_node is not null)
        {
            await _node.DisposeAsync().ConfigureAwait(false);
            _node = null;
            log?.LogInformation("Shutdown: node disposed; discovery, hub and host are stopped.");
        }

        if (_instanceServer is not null)
        {
            await _instanceServer.DisposeAsync().ConfigureAwait(false);
            _instanceServer = null;
            log?.LogInformation("Shutdown: instance server stopped.");
        }

        _instanceLock?.Dispose();
        _instanceLock = null;
        log?.LogInformation("Shutdown: instance lock released.");
    }

    private static void ShowStartupError(IClassicDesktopStyleApplicationLifetime desktop, Exception exception,
        int? port, MainWindow? existing = null)
    {
        var window = existing ?? new MainWindow();
        window.ShowStartupError(exception, port);
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    public static string AppVersion() => AppInfo.Version;

    /// <summary>
    /// Checks GitHub at most once a day when the user allows it, and never waits for the answer
    /// beyond the client's 5 s timeout. Failures are silent: the About window can retry on demand.
    /// </summary>
    private static async Task CheckForUpdatesAtStartupAsync(ISettingsStore store, AppSettings settings,
        MainViewModel viewModel)
    {
        try
        {
            if (!settings.CheckForUpdates)
                return;
            var now = DateTimeOffset.UtcNow;
            if (settings.LastUpdateCheckUtc is { } last && now - last < TimeSpan.FromDays(1))
                return;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var result = await new Core.Updates.UpdateChecker(http, AppInfo.RepositoryUrl)
                .CheckAsync(AppInfo.Version).ConfigureAwait(false);

            // The settings in use, not the copy read at startup: a status or setting changed while the
            // check was running must not be written back to its old value.
            var current = viewModel.Chat.Settings;
            current.LastUpdateCheckUtc = now;
            await store.SaveAsync(current).ConfigureAwait(false);

            if (result.HasUpdate && result.LatestVersion is { } latest)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => viewModel.ReportUpdateAvailable(latest));
        }
        catch (Exception)
        {
            // An update check is a courtesy; it must never break startup.
        }
    }

    /// <summary>
    /// Removes clipboard PNGs that are older than 30 days and that no saved transfer card points at.
    /// Only the "pasted" folder inside the app data folder is touched, and a failure is not worth a dialog.
    /// </summary>
    private static async Task CleanPastedImagesAsync(MessengerNode node, string dataDirectory)
    {
        try
        {
            var saved = await node.GetSavedPathsAsync().ConfigureAwait(false);
            PastedImageStore.Cleanup(PastedImageStore.ForDataFolder(dataDirectory), DateTimeOffset.UtcNow, saved);
        }
        catch (Exception)
        {
            // Housekeeping only.
        }
    }

    /// <summary>Starts the app at login while another copy runs: leave quietly, never show a dialog.</summary>
    private static Task<InstanceAction> QuietAlreadyRunningAsync(RunningInstance instance) =>
        Task.FromResult(InstanceAction.Cancel);

    /// <summary>
    /// Updates an existing login entry that names an older installation. A missing entry stays
    /// missing, because the user may have turned it off in the OS.
    /// </summary>
    private static void RefreshStartupEntry(IStartupRegistrar registrar)
    {
        try
        {
            StartupEntrySync.RefreshStaleEntry(registrar);
        }
        catch (Exception)
        {
            // Start at login is a convenience; it must never stop the app from starting.
        }
    }

    /// <summary>Asks the user what to do about the instance that is already running.</summary>
    private static Task<InstanceAction> AskRunningInstanceAsync(RunningInstance instance)
    {
        var completion = new TaskCompletionSource<InstanceAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var dialog = new RunningInstanceWindow(instance);
            dialog.Closed += (_, _) => completion.TrySetResult(dialog.Action);
            dialog.Show();
        });
        return completion.Task;
    }

    /// <summary>Answers a second launch: report the version, raise the window, or shut down cleanly.</summary>
    private InstanceReply HandleInstanceCommand(InstanceCommand command, MainWindow window,
        IClassicDesktopStyleApplicationLifetime desktop)
    {
        switch (command)
        {
            case InstanceCommand.Show:
                _activationLogger?.LogInformation("Activation: Show requested by a second launch.");
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowWindow(window, _activationLogger));
                break;
            case InstanceCommand.Shutdown:
                // Let the reply reach the other process before this one exits.
                _ = Task.Run(async () =>
                {
                    await Task.Delay(200);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => RequestShutdown(() => desktop.Shutdown()));
                });
                break;
        }
        return new InstanceReply(true, AppVersion(), ProcessId: Environment.ProcessId);
    }

    /// <summary>Subscribes to activation events and, on macOS, installs the reopen fallback.</summary>
    private void AttachActivationHandling(MainWindow window)
    {
        try
        {
            _activationLog = new FileLoggerProvider(Path.Combine(MessengerOptions.DefaultDataDirectory(), "logs"));
            _activationLogger = _activationLog.CreateLogger("LanMessenger.App.Activation");
            // Windows closes a crashed app without a word, so leave the reason in the log.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                _activationLogger?.LogCritical(e.ExceptionObject as Exception, "Crash: the app stops on an unhandled error.");
        }
        catch (Exception ex)
        {
            _activationLog = null;
            _activationLogger = null;
            System.Diagnostics.Trace.TraceWarning($"Activation log unavailable: {ex.Message}");
        }

        _activationSubscription = AttachActivationHandling(window, ActivationSource(Current), _activationLogger);
        if (OperatingSystem.IsMacOS())
            MacReopenHook.TryInstall(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowWindow(window, _activationLogger)), _activationLogger);
    }

    /// <summary>
    /// Avalonia 12 exposes activation as an optional application feature; the classic desktop lifetime
    /// does not implement <see cref="IActivatableLifetime"/>, so testing the lifetime for it subscribes to
    /// nothing and a Dock or Finder click after hiding to the tray is never seen.
    /// </summary>
    public static IActivationSource? ActivationSource(Application? application) =>
        ActivatableLifetime(application) is { } lifetime ? new AvaloniaActivationSource(lifetime) : null;

    public static IActivatableLifetime? ActivatableLifetime(Application? application) =>
        application?.TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;

    public static IDisposable? AttachActivationHandling(MainWindow window, IActivationSource? source, ILogger? logger = null)
    {
        if (source is null)
        {
            logger?.LogInformation("Activation: no activatable lifetime feature on this platform.");
            return null;
        }

        var subscription = source.Subscribe(kind =>
        {
            logger?.LogInformation("Activation: {Kind} received.", kind);
            HandleActivation(kind, window, source);
            logger?.LogInformation("Activation: {Kind} handled; window visible={Visible}, state={State}, active={Active}.",
                kind, window.IsVisible, window.WindowState, window.IsActive);
        });
        logger?.LogInformation("Activation: subscribed to {Source}.", source.GetType().Name);
        return subscription;
    }

    /// <summary>
    /// macOS reopens the running app on a Dock or Finder click instead of starting a second
    /// process; route that through the same show path as the "Show it" reply.
    /// </summary>
    public static void HandleActivation(ActivationKind kind, MainWindow window) =>
        HandleActivation(kind, window, null);

    private static void HandleActivation(ActivationKind kind, MainWindow window, IActivationSource? source)
    {
        if (kind != ActivationKind.Reopen)
            return;

        // The app itself can still be in the background, not only the window hidden.
        source?.TryLeaveBackground();
        ShowWindow(window);
    }

    private static void ShowWindow(MainWindow window, ILogger? logger = null)
    {
        logger?.LogInformation("Show: requested; visible={Visible}, state={State}.", window.IsVisible, window.WindowState);
        // On Linux first, while minimized too: setting WindowState there sends a request that the desktop
        // can refuse with a notification.
        var activated = window.IsVisible && LinuxWindowActivator.TryActivate(window);
        if (!activated)
        {
            if (!window.IsVisible || window.WindowState == WindowState.Minimized)
            {
                window.Show();
                window.WindowState = WindowState.Normal;
            }
            window.Activate();
        }
        logger?.LogInformation("Show: done; visible={Visible}, state={State}, active={Active}.",
            window.IsVisible, window.WindowState, window.IsActive);
    }

    /// <summary>
    /// The macOS application menu (App.axaml). A dialog needs a visible owner, so a window that is in the
    /// tray is shown first.
    /// </summary>
    private void OnAppMenuAboutClick(object? sender, EventArgs e) => WithMainWindow(window => window.ShowAbout());

    private void OnAppMenuSettingsClick(object? sender, EventArgs e) => WithMainWindow(window => window.ShowSettings());

    private void WithMainWindow(Action<MainWindow> action)
    {
        // There is no main window yet while the "already running" question is open.
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            return;
        ShowWindow(window, _activationLogger);
        action(window);
    }

    private void SetupTray(MainWindow window, IClassicDesktopStyleApplicationLifetime desktop, bool enabled)
    {
        if (!enabled)
            return;
        try
        {
            var iconUri = new Uri("avares://LanMessenger/Assets/app.ico");
            var icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(iconUri));
            var menu = new NativeMenu();
            var show = new NativeMenuItem("Show Messenger");
            show.Click += (_, _) => ShowWindow(window, _activationLogger);
            var exit = new NativeMenuItem("Exit");
            exit.Click += (_, _) => RequestShutdown(() => desktop.Shutdown());
            menu.Items.Add(show);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);
            // The other systems report a click on the icon themselves (Clicked below).
            if (OperatingSystem.IsMacOS())
                MenuDoubleClick.Attach(menu, () => ShowWindow(window, _activationLogger));

            _tray = new TrayIcon
            {
                Icon = icon,
                ToolTipText = "LAN Messenger",
                Menu = menu,
                IsVisible = true
            };
            TrayIcon.SetIcons(this, new TrayIcons { _tray });
            _tray.Clicked += (_, _) => ShowWindow(window, _activationLogger);
            _trayAvailable = true;
        }
        catch
        {
            // Tray support depends on the desktop environment; the app works without it.
            _trayAvailable = false;
        }
    }

    public bool TrayAvailable => _trayAvailable;

    /// <summary>
    /// Shows the single "New messages" popup. The view model has already decided whether the message
    /// is announced at all (it adds no row for a conversation open in the focused window), so an empty
    /// popup model means nothing to show; an open popup picks the message up through its rows.
    /// </summary>
    private void ShowIncoming(MainWindow window, MainViewModel vm)
    {
        if (vm.NewMessages.Rows.Count == 0)
            return;
        if (_popup is not null)
            return;                         // never stack popups: the open one grew a row instead

        try
        {
            var popup = new MessagePopupWindow(vm.NewMessages, window);
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_popup, popup))
                    _popup = null;
            };
            _popup = popup;
            // No owner: Avalonia refuses to show a window whose owner is hidden in the tray, and hiding
            // or minimizing the owner would take the popup with it. It is topmost without one.
            popup.Show();
        }
        catch (Exception ex)
        {
            // The message itself is safe in the conversation; an announcement must not end the app.
            _popup = null;
            _activationLogger?.LogError(ex, "Popup: could not be shown.");
        }
    }

    /// <summary>Messages and file offers both announce themselves through the popup's view model.</summary>
    internal void AttachPopup(MainWindow window, MainViewModel viewModel)
    {
        viewModel.NewMessages.Announced += (_, _) => ShowIncoming(window, viewModel);
        viewModel.NewMessages.OpenRequested += (_, nodeId) => OpenFromPopup(window, viewModel, nodeId);
    }

    /// <summary>Test seam: the popup that is open now.</summary>
    internal MessagePopupWindow? Popup => _popup;

    /// <summary>Open brings the main window forward (restoring it from the tray) and then selects the conversation.</summary>
    private void OpenFromPopup(MainWindow window, MainViewModel vm, string nodeId)
    {
        ShowWindow(window, _activationLogger);
        // Another conversation starts at its newest item by itself. The one that was open already may
        // still be scrolled up, and Open must show the message that the popup announced.
        var alreadyOpen = vm.SelectedPeer?.NodeId == nodeId;
        vm.OpenConversation(nodeId);
        if (alreadyOpen)
            window.ShowNewestMessage();
    }

    public static void ApplyTheme(string theme)
    {
        if (Current is null)
            return;
        Current.RequestedThemeVariant = theme switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    public void ExitApplication()
    {
        if (ExitActionOverride is { } action)
        {
            RequestShutdown(action);
            return;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            RequestShutdown(() => desktop.Shutdown());
    }
}

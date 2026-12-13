using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Messenger.App.ViewModels;
using Messenger.App.Views;
using Messenger.Core;
using Messenger.Core.Hosting;
using Messenger.Core.Instance;
using Messenger.Core.Storage;

namespace Messenger.App;

public partial class App : Application
{
    private MessengerNode? _node;
    private InstanceLock? _instanceLock;
    private InstanceServer? _instanceServer;
    private bool _trayAvailable;
    private TrayIcon? _tray;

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
                MinimizeToTray = settings.MinimizeToTray
            };
            options.UnicastTargets.AddRange(settings.ManualPeers);

            var guard = await InstanceGuard.AcquireAsync(dataDirectory, AppVersion(), AskRunningInstanceAsync,
                settings.HubPort);
            if (!guard.ShouldStart)
            {
                if (!string.IsNullOrEmpty(guard.Message))
                    ShowStartupError(desktop, new InvalidOperationException(guard.Message), settings.HubPort);
                desktop.Shutdown();
                return;
            }

            _instanceLock = guard.Lock;
            window = new MainWindow();
            _instanceServer = new InstanceServer(dataDirectory,
                command => HandleInstanceCommand(command, window, desktop));
            _instanceServer.Start();

            var node = await MessengerNode.CreateAsync(options, store);
            _node = node;

            var viewModel = new MainViewModel(node, settings);
            viewModel.IncomingMessage += (_, message) => ShowIncoming(window, message);

            node.Transfers.ConflictResolver = async (request, ct) =>
                await Avalonia.Threading.Dispatcher.UIThread
                    .InvokeAsync(() => window.AskNameConflictAsync(request))
                    .ConfigureAwait(false);

            window.DataContext = viewModel;
            window.AttachViewModel(viewModel);
            SetupTray(window, desktop, settings.MinimizeToTray);
            if (desktop is IActivatableLifetime activatable)
                activatable.Activated += (_, e) => HandleActivation(e.Kind, window);
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();

            desktop.Exit += async (_, _) =>
            {
                if (_node is not null)
                    await _node.DisposeAsync();
                if (_instanceServer is not null)
                    await _instanceServer.DisposeAsync();
                _instanceLock?.Dispose();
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

    private static void ShowStartupError(IClassicDesktopStyleApplicationLifetime desktop, Exception exception,
        int? port, MainWindow? existing = null)
    {
        var window = existing ?? new MainWindow();
        window.ShowStartupError(exception, port);
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    public static string AppVersion()
    {
        var version = typeof(App).Assembly.GetName().Version;
        return version is null ? "unknown" : $"{version.Major}.{version.Minor}.{version.Build}";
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
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowWindow(window));
                break;
            case InstanceCommand.Shutdown:
                // Let the reply reach the other process before this one exits.
                _ = Task.Run(async () =>
                {
                    await Task.Delay(200);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => desktop.Shutdown());
                });
                break;
        }
        return new InstanceReply(true, AppVersion(), ProcessId: Environment.ProcessId);
    }

    /// <summary>
    /// macOS reopens the running app on a Dock or Finder click instead of starting a second
    /// process; route that through the same show path as the "Show it" reply.
    /// </summary>
    public static void HandleActivation(ActivationKind kind, MainWindow window)
    {
        if (kind == ActivationKind.Reopen)
            ShowWindow(window);
    }

    private static void ShowWindow(MainWindow window)
    {
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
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
            show.Click += (_, _) => ShowWindow(window);
            var exit = new NativeMenuItem("Exit");
            exit.Click += (_, _) => desktop.Shutdown();
            menu.Items.Add(show);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);

            _tray = new TrayIcon
            {
                Icon = icon,
                ToolTipText = "LAN Messenger",
                Menu = menu,
                IsVisible = true
            };
            TrayIcon.SetIcons(this, new TrayIcons { _tray });
            _tray.Clicked += (_, _) => ShowWindow(window);
            _trayAvailable = true;
        }
        catch
        {
            // Tray support depends on the desktop environment; the app works without it.
            _trayAvailable = false;
        }
    }

    public bool TrayAvailable => _trayAvailable;

    private void ShowIncoming(MainWindow window, Messenger.Core.Models.ChatMessage message)
    {
        if (_node is null || !_node.Settings.ShowMessagePopups)
            return;
        if (window.IsActive && window.DataContext is MainViewModel vm &&
            vm.SelectedPeer?.NodeId == message.PeerNodeId)
            return;

        var popup = new MessagePopupWindow(message, window);
        popup.Show(window);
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
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }
}

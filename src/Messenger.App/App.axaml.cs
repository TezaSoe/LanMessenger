using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Messenger.App.ViewModels;
using Messenger.App.Views;
using Messenger.Core;
using Messenger.Core.Hosting;
using Messenger.Core.Storage;

namespace Messenger.App;

public partial class App : Application
{
    private MessengerNode? _node;
    private bool _trayAvailable;
    private TrayIcon? _tray;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            _ = InitializeAsync(window, desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeAsync(MainWindow window, IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var dataDirectory = MessengerOptions.DefaultDataDirectory();
            var store = new JsonSettingsStore(dataDirectory);
            var settings = await store.LoadAsync();
            settings.DownloadDirectory ??= Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Messenger");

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

            var node = await MessengerNode.CreateAsync(options, store);
            _node = node;

            var viewModel = new MainViewModel(node, settings);
            viewModel.IncomingMessage += (_, message) => ShowIncoming(window, message);

            window.DataContext = viewModel;
            window.AttachViewModel(viewModel);
            SetupTray(window, desktop, settings.MinimizeToTray);
            desktop.Exit += async (_, _) =>
            {
                if (_node is not null)
                    await _node.DisposeAsync();
            };

            await viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            window.ShowStartupError(ex);
        }
    }

    private void SetupTray(MainWindow window, IClassicDesktopStyleApplicationLifetime desktop, bool enabled)
    {
        if (!enabled)
            return;
        try
        {
            var iconUri = new Uri("avares://Messenger.App/Assets/app.ico");
            var icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(iconUri));
            var menu = new NativeMenu();
            var show = new NativeMenuItem("Show Messenger");
            show.Click += (_, _) =>
            {
                window.Show();
                window.WindowState = WindowState.Normal;
                window.Activate();
            };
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
            _tray.Clicked += (_, _) =>
            {
                window.Show();
                window.WindowState = WindowState.Normal;
                window.Activate();
            };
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

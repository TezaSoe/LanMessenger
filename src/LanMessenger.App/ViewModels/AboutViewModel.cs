using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LanMessenger.App.Services;
using LanMessenger.Core;
using LanMessenger.Core.Updates;

namespace LanMessenger.App.ViewModels;

/// <summary>Backs Help &gt; About: version and build facts, the data folder, and the on-demand update check.</summary>
public partial class AboutViewModel : ObservableObject
{
    private readonly AppSettings? _settings;
    private readonly IUrlLauncher _launcher;
    private readonly Func<UpdateChecker> _checker;
    private string? _releaseUrl;

    public AboutViewModel(AppSettings? settings = null, IUrlLauncher? launcher = null,
        Func<UpdateChecker>? checker = null)
    {
        _settings = settings;
        _launcher = launcher ?? new PlatformUrlLauncher();
        _checker = checker ?? (() =>
        {
            // Somebody waits for this answer, so a slow connection gets more time than the check at startup.
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            return new UpdateChecker(http, AppInfo.RepositoryUrl);
        });
        _releaseUrl = $"{AppInfo.RepositoryUrl}/releases/latest";
    }

    public string Title => "LAN Messenger";
    public string Version => $"Version {AppInfo.Version}";
    public string BuildLine => $"Built {AppInfo.BuildDate} · commit {AppInfo.Commit}";
    public string RuntimeLine => $"{AppInfo.DotNetVersion} · Avalonia {AppInfo.AvaloniaVersion}";
    public string DataFolder => AppInfo.DataFolder;
    public string RepositoryUrl => AppInfo.RepositoryUrl;
    public string License => $"License: {AppInfo.License}";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    private bool _isChecking;

    [ObservableProperty] private string _updateMessage = "Check GitHub for a newer release.";

    [RelayCommand(CanExecute = nameof(CanCheckNow))]
    private async Task CheckNowAsync()
    {
        IsChecking = true;
        UpdateMessage = "Checking GitHub…";
        try
        {
            var result = await _checker().CheckAsync(AppInfo.Version).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(result.ReleaseUrl))
                _releaseUrl = result.ReleaseUrl;
            if (_settings is not null && result.Status != UpdateStatus.Failed)
                _settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            UpdateMessage = result.Status switch
            {
                UpdateStatus.UpdateAvailable => $"Version {result.LatestVersion} is available.",
                UpdateStatus.UpToDate => $"You have the newest version ({AppInfo.Version}).",
                _ => $"Could not check for updates: {result.Error}"
            };
        }
        finally
        {
            IsChecking = false;
        }
    }

    private bool CanCheckNow() => !IsChecking;

    [RelayCommand]
    private void OpenReleasePage() => _launcher.OpenUrl(_releaseUrl ?? $"{AppInfo.RepositoryUrl}/releases");

    [RelayCommand]
    private void OpenRepository() => _launcher.OpenUrl(AppInfo.RepositoryUrl);

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            new PlatformFileLauncher().ShowInFolder(AppInfo.DataFolder);
        }
        catch (Exception)
        {
            // The path is also shown as selectable text.
        }
    }
}

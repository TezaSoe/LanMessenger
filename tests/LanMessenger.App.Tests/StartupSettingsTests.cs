using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LanMessenger.App.Services;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Startup;
using LanMessenger.Core.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LanMessenger.App.Tests;

public class StartupSettingsTests
{
    private sealed class FakeStartup : IStartupRegistrar
    {
        public bool Enabled { get; set; }
        public bool Fail { get; set; }
        public int Writes { get; private set; }

        public string ExecutablePath => "/opt/lanmessenger/LanMessenger";
        public StringComparison PathComparison => StringComparison.Ordinal;

        public StartupEntry Read() => new(Enabled, Enabled ? ExecutablePath : null);

        public StartupUpdate SetEnabled(bool enabled)
        {
            Writes++;
            if (Fail)
                return StartupUpdate.Failed("The system rejected the change.", Enabled);
            Enabled = enabled;
            return StartupUpdate.Success(enabled);
        }
    }

    [AvaloniaFact]
    public void The_checkbox_shows_the_real_os_state_when_settings_open()
    {
        var startup = new FakeStartup { Enabled = true };
        var window = new SettingsWindow(new StubChatService(), new AppSettings(), startup);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var checkbox = window.FindControl<CheckBox>("StartAtLoginCheckBox");
        Assert.NotNull(checkbox);
        Assert.True(checkbox!.IsChecked);
        Assert.True(checkbox.IsEnabled);

        var off = new FakeStartup();
        var second = new SettingsWindow(new StubChatService(), new AppSettings(), off);
        second.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.False(second.FindControl<CheckBox>("StartAtLoginCheckBox")!.IsChecked);
    }

    [AvaloniaFact]
    public void Turning_it_on_writes_the_entry_and_turning_it_off_removes_it()
    {
        var startup = new FakeStartup();
        var viewModel = new SettingsViewModel(new StubChatService(), new AppSettings(), startup);
        Assert.False(viewModel.StartAtLogin);

        viewModel.StartAtLogin = true;
        Assert.Equal(1, startup.Writes);
        Assert.True(startup.Enabled);
        Assert.False(viewModel.HasStartupError);

        viewModel.StartAtLogin = false;
        Assert.Equal(2, startup.Writes);
        Assert.False(startup.Enabled);
    }

    [AvaloniaFact]
    public void A_failed_change_keeps_the_checkbox_at_the_real_state_and_shows_the_error()
    {
        var startup = new FakeStartup { Fail = true };
        var viewModel = new SettingsViewModel(new StubChatService(), new AppSettings(), startup);

        viewModel.StartAtLogin = true;

        Assert.False(viewModel.StartAtLogin);
        Assert.True(viewModel.HasStartupError);
        Assert.Contains("rejected", viewModel.StartupError);
        Assert.False(startup.Enabled);
    }

    [AvaloniaFact]
    public void The_checkbox_is_disabled_when_no_registrar_is_available()
    {
        var viewModel = new SettingsViewModel(new StubChatService(), new AppSettings());

        Assert.False(viewModel.CanChangeStartup);
        viewModel.StartAtLogin = true;
        Assert.False(viewModel.HasStartupError);
    }

    [Fact]
    public async Task The_startup_cleanup_keeps_a_pasted_png_only_a_transfer_file_points_at()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lanmessenger-cleanup-tests-" + Guid.NewGuid().ToString("N"));
        var pastedFolder = Path.Combine(directory, "pasted");
        Directory.CreateDirectory(pastedFolder);
        var png = PastedImageStore.NextFilePath(pastedFolder, DateTimeOffset.UtcNow);
        await File.WriteAllBytesAsync(png, [1, 2, 3]);
        File.SetLastWriteTimeUtc(png, DateTime.UtcNow.AddDays(-60));
        var other = Path.Combine(pastedFolder, "nobody-wants-this.png");
        await File.WriteAllBytesAsync(other, [1, 2, 3]);
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-60));

        var databasePath = Path.Combine(directory, LocalStoreNotice.FileName);
        var options = new DbContextOptionsBuilder<MessengerDbContext>().UseSqlite($"Data Source={databasePath}").Options;
        var factory = new CleanupFactory(options);
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();
        await new EfTransferStore(factory).SaveAsync(new TransferRecord
        {
            Id = Guid.NewGuid(), LocalNodeId = "local", PeerNodeId = "alice", PeerName = "Alice",
            Title = "photo.png", State = "completed", IsIncoming = false, TimestampUnixMs = 1000,
            Files =
            [
                new TransferFileRecord
                {
                    Id = Guid.NewGuid(), FileId = "f1", Position = 0, RelativePath = "photo.png",
                    SizeBytes = 3, Sha256 = "hash", LocalPath = png, IsCompleted = true
                }
            ]
        });

        var removed = PastedImageStore.Cleanup(pastedFolder, DateTimeOffset.UtcNow,
            await new EfTransferStore(factory).GetSavedPathsAsync());

        Assert.Equal(1, removed);
        Assert.True(File.Exists(png), "a pasted image a saved transfer points at must survive the cleanup");
        Assert.False(File.Exists(other));
        SqliteConnection.ClearAllPools();
        Directory.Delete(directory, recursive: true);
    }

    private sealed class CleanupFactory(DbContextOptions<MessengerDbContext> options)
        : IDbContextFactory<MessengerDbContext>
    {
        public MessengerDbContext CreateDbContext() => new(options);
        public Task<MessengerDbContext> CreateDbContextAsync(CancellationToken ct = default) =>
            Task.FromResult(CreateDbContext());
    }
}

using LanMessenger.Core.Startup;
using Xunit;

namespace LanMessenger.Core.Tests;

public class StartupRegistrarTests
{
    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lanmessenger-startup-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class FakeRunKey : IWindowsRunKey
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public string? GetValue(string name) => Values.GetValueOrDefault(name);

        public void SetValue(string name, string value) => Values[name] = value;

        public void DeleteValue(string name) => Values.Remove(name);
    }

    // ---- Linux (freedesktop autostart) ----

    [Fact]
    public void Linux_is_off_by_default_and_writes_nothing()
    {
        using var temp = new TempDir();
        var registrar = new LinuxStartupRegistrar("/opt/lanmessenger/LanMessenger", temp.Path);

        Assert.False(registrar.Read().Enabled);
        Assert.False(File.Exists(registrar.DesktopEntryPath));
    }

    [Fact]
    public void Linux_round_trips_a_path_with_spaces_quotes_and_non_ascii_characters()
    {
        using var temp = new TempDir();
        var executable = "/opt/My Apps/LAN \"Messenger\"/$HOME/back`tick/ünïcode";
        var registrar = new LinuxStartupRegistrar(executable, temp.Path);

        var update = registrar.SetEnabled(true);

        Assert.True(update.Ok);
        Assert.True(File.Exists(registrar.DesktopEntryPath));
        var entry = registrar.Read();
        Assert.True(entry.Enabled);
        Assert.Equal(executable, entry.TargetPath);

        var content = File.ReadAllText(registrar.DesktopEntryPath);
        Assert.Contains("Exec=\"", content);
        Assert.Contains("--background", content);
        Assert.Contains("[Desktop Entry]", content);
        Assert.Contains(LinuxStartupRegistrar.QuoteArgument(executable), content);
    }

    [Fact]
    public void Linux_disabling_removes_only_the_autostart_entry()
    {
        using var temp = new TempDir();
        var other = System.IO.Path.Combine(temp.Path, "unrelated.txt");
        File.WriteAllText(other, "keep me");
        var registrar = new LinuxStartupRegistrar("/opt/lanmessenger/LanMessenger", temp.Path);
        registrar.SetEnabled(true);

        var update = registrar.SetEnabled(false);

        Assert.True(update.Ok);
        Assert.False(update.Enabled);
        Assert.False(File.Exists(registrar.DesktopEntryPath));
        Assert.True(File.Exists(other));
        Assert.False(registrar.Read().Enabled);
    }

    [Fact]
    public void Linux_sync_updates_an_entry_that_names_an_older_install()
    {
        using var temp = new TempDir();
        new LinuxStartupRegistrar("/opt/lanmessenger-1.0/LanMessenger", temp.Path).SetEnabled(true);
        var current = new LinuxStartupRegistrar("/opt/lanmessenger-1.1/LanMessenger", temp.Path);
        Assert.NotEqual(current.ExecutablePath, current.Read().TargetPath);

        var update = StartupEntrySync.RefreshStaleEntry(current);

        Assert.True(update.Ok);
        Assert.Equal(current.ExecutablePath, current.Read().TargetPath);
    }

    [Fact]
    public void Sync_never_creates_an_entry_that_the_user_turned_off()
    {
        using var temp = new TempDir();
        var registrar = new LinuxStartupRegistrar("/opt/lanmessenger/LanMessenger", temp.Path);

        var update = StartupEntrySync.RefreshStaleEntry(registrar);

        Assert.True(update.Ok);
        Assert.False(update.Enabled);
        Assert.False(File.Exists(registrar.DesktopEntryPath));
    }

    // ---- macOS (LaunchAgent) ----

    [Fact]
    public void Mac_writes_a_launch_agent_that_opens_the_app_bundle_in_the_background()
    {
        using var temp = new TempDir();
        var home = System.IO.Path.Combine(temp.Path, "Users", "Test User");
        var bundle = "/Users/tester/Applications/LAN Messenger & Co.app";
        var executable = System.IO.Path.Combine(bundle, "Contents", "MacOS", "LanMessenger");
        var registrar = new MacStartupRegistrar(executable, home);

        var update = registrar.SetEnabled(true);

        Assert.True(update.Ok);
        Assert.True(File.Exists(registrar.PlistPath));
        var entry = registrar.Read();
        Assert.True(entry.Enabled);
        Assert.Equal(bundle, entry.TargetPath);

        var plist = File.ReadAllText(registrar.PlistPath);
        Assert.Contains("org.lanmessenger.LanMessenger", plist);
        Assert.Contains("<string>/usr/bin/open</string>", plist);
        Assert.Contains("<string>-g</string>", plist);
        Assert.Contains("<string>-a</string>", plist);
        Assert.Contains("<string>--args</string>", plist);
        Assert.Contains("<string>--background</string>", plist);
        Assert.Contains("<key>RunAtLoad</key>", plist);
        Assert.Contains("LAN Messenger &amp; Co.app", plist);
        Assert.DoesNotContain("LAN Messenger & Co.app<", plist);
    }

    [Fact]
    public void Mac_refuses_a_translocated_app_and_tells_the_user_to_move_it_to_Applications()
    {
        using var temp = new TempDir();
        var home = System.IO.Path.Combine(temp.Path, "home");
        var executable = "/private/var/folders/ab/AppTranslocation/123/d/LAN Messenger.app/Contents/MacOS/LanMessenger";
        var registrar = new MacStartupRegistrar(executable, home);

        var update = registrar.SetEnabled(true);

        Assert.False(update.Ok);
        Assert.False(update.Enabled);
        Assert.False(File.Exists(registrar.PlistPath));
        Assert.Contains("Applications", update.Error);
    }

    [Fact]
    public void Mac_refuses_when_the_app_is_not_inside_a_bundle()
    {
        using var temp = new TempDir();
        var registrar = new MacStartupRegistrar("/usr/local/bin/LanMessenger", temp.Path);

        var update = registrar.SetEnabled(true);

        Assert.False(update.Ok);
        Assert.Contains("Applications", update.Error);
        Assert.False(File.Exists(registrar.PlistPath));
    }

    [Fact]
    public void Mac_disabling_removes_the_launch_agent()
    {
        using var temp = new TempDir();
        var executable = "/Users/tester/Applications/LAN Messenger.app/Contents/MacOS/LanMessenger";
        var registrar = new MacStartupRegistrar(executable, temp.Path);
        registrar.SetEnabled(true);

        var update = registrar.SetEnabled(false);

        Assert.True(update.Ok);
        Assert.False(File.Exists(registrar.PlistPath));
        Assert.False(registrar.Read().Enabled);
    }

    [Fact]
    public void Mac_sync_updates_an_agent_that_opens_an_older_bundle()
    {
        using var temp = new TempDir();
        var oldBundle = "/Users/tester/Applications/LAN Messenger.app";
        var newBundle = "/Users/tester/Applications/LAN Messenger 1.1.app";
        new MacStartupRegistrar(System.IO.Path.Combine(oldBundle, "Contents", "MacOS", "LanMessenger"), temp.Path)
            .SetEnabled(true);
        var current = new MacStartupRegistrar(System.IO.Path.Combine(newBundle, "Contents", "MacOS", "LanMessenger"),
            temp.Path);

        StartupEntrySync.RefreshStaleEntry(current);

        Assert.Equal(newBundle, current.Read().TargetPath);
    }

    [Theory]
    [InlineData("/Applications/LAN Messenger.app/Contents/MacOS/LanMessenger")]
    [InlineData("/Applications/LAN Messenger.app\\Contents\\MacOS\\LanMessenger")]
    public void Mac_bundle_path_keeps_its_separators_on_every_test_machine(string executable)
    {
        Assert.Equal("/Applications/LAN Messenger.app", MacStartupRegistrar.AppBundle(executable));
    }

    // ---- Windows (per-user Run key) ----

    [Fact]
    public void Windows_writes_a_quoted_run_value_with_the_background_argument()
    {
        var key = new FakeRunKey();
        var executable = @"C:\Program Files\LAN Messenger\LanMessenger.exe";
        var registrar = new WindowsStartupRegistrar(executable, key);

        var update = registrar.SetEnabled(true);

        Assert.True(update.Ok);
        Assert.Equal($"\"{executable}\" --background", key.Values[WindowsStartupRegistrar.ValueName]);
        var entry = registrar.Read();
        Assert.True(entry.Enabled);
        Assert.Equal(executable, entry.TargetPath);
    }

    [Fact]
    public void Windows_disabling_deletes_the_value()
    {
        var key = new FakeRunKey();
        var registrar = new WindowsStartupRegistrar(@"C:\Apps\LanMessenger.exe", key);
        registrar.SetEnabled(true);

        var update = registrar.SetEnabled(false);

        Assert.True(update.Ok);
        Assert.False(update.Enabled);
        Assert.DoesNotContain(WindowsStartupRegistrar.ValueName, key.Values.Keys);
        Assert.False(registrar.Read().Enabled);
    }

    [Fact]
    public void Windows_sync_updates_a_value_that_names_an_older_install()
    {
        var key = new FakeRunKey
        {
            Values = { [WindowsStartupRegistrar.ValueName] = "\"C:\\Old\\LanMessenger.exe\" --background" }
        };
        var registrar = new WindowsStartupRegistrar(@"C:\New\LanMessenger.exe", key);

        StartupEntrySync.RefreshStaleEntry(registrar);

        Assert.Equal("\"C:\\New\\LanMessenger.exe\" --background", key.Values[WindowsStartupRegistrar.ValueName]);
    }

    [Fact]
    public void Windows_path_comparison_ignores_case()
    {
        var key = new FakeRunKey
        {
            Values = { [WindowsStartupRegistrar.ValueName] = "\"C:\\apps\\lanmessenger.exe\" --background" }
        };
        var registrar = new WindowsStartupRegistrar(@"C:\Apps\LanMessenger.exe", key);

        StartupEntrySync.RefreshStaleEntry(registrar);

        Assert.Equal("\"C:\\apps\\lanmessenger.exe\" --background", key.Values[WindowsStartupRegistrar.ValueName]);
    }
}

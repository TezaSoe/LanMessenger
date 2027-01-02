using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using Xunit;

namespace LanMessenger.App.Tests;

public class SettingsTabsTests
{
    [AvaloniaFact]
    public void Settings_opens_on_General_and_the_LAN_key_is_under_Security()
    {
        var window = Open();
        var tabs = window.FindControl<TabControl>("SettingsTabs")!;
        var key = window.FindControl<TextBox>("LanKeyBox")!;

        Assert.Equal(["General", "Security"], tabs.Items.OfType<TabItem>().Select(t => (string)t.Header!));
        Assert.Equal(0, tabs.SelectedIndex);
        Assert.Contains(key, window.FindControl<TabItem>("SecurityTab")!.GetLogicalDescendants());
        Assert.False(key.IsEffectivelyVisible && key.Bounds.Width > 0);

        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.True(key.Bounds.Width > 0);
        window.Close();
    }

    [AvaloniaFact]
    public void Save_keeps_the_changes_of_both_tabs()
    {
        var window = Open();
        var viewModel = (SettingsViewModel)window.DataContext!;
        viewModel.DownloadDirectory = "/tmp/received";
        window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        window.FindControl<TextBox>("LanKeyBox")!.Text = "a key";

        Click(window, "SaveButton");

        // The LAN key needs a restart, so the window stays open and says so on the tab in use.
        Assert.Equal(1, window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex);
        Assert.Contains("Restart the app", viewModel.StatusMessage);
        Assert.Equal("a key", viewModel.LanKey);
        Assert.Equal("/tmp/received", viewModel.DownloadDirectory);
        AssertInsideWindow(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_refused_value_brings_its_tab_to_the_front()
    {
        var window = Open();
        var viewModel = (SettingsViewModel)window.DataContext!;
        var tabs = window.FindControl<TabControl>("SettingsTabs")!;
        viewModel.UserName = "";
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();

        Click(window, "SaveButton");

        Assert.Equal(0, tabs.SelectedIndex);
        Assert.Equal("Your name cannot be empty.", viewModel.StatusMessage);
        AssertInsideWindow(window);
        window.Close();
    }

    private static SettingsWindow Open()
    {
        var window = new SettingsWindow(new StubChatService(), new AppSettings { UserName = "Ada" }) { Height = 400 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Click(Window window, string name)
    {
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The message and the buttons are fully visible, below the tabs and not over each other.</summary>
    private static void AssertInsideWindow(Window window)
    {
        double Top(Control c) => c.TranslatePoint(default, window)!.Value.Y;
        var tabs = window.FindControl<TabControl>("SettingsTabs")!;
        var card = window.FindControl<Border>("StatusCard")!;
        var save = window.FindControl<Button>("SaveButton")!;
        Assert.True(card.IsVisible && card.Bounds.Height > 0);
        Assert.True(Top(tabs) + tabs.Bounds.Height <= Top(card) + 0.5);
        Assert.True(Top(card) + card.Bounds.Height <= Top(save) + 0.5);
        Assert.True(Top(save) + save.Bounds.Height <= window.ClientSize.Height + 0.5);
    }
}

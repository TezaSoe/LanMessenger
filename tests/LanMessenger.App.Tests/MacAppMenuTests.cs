using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using LanMessenger.App.Views;
using Xunit;

namespace LanMessenger.App.Tests;

public class MacAppMenuTests
{
    [AvaloniaFact]
    public void The_application_menu_has_our_items_and_leaves_Quit_to_the_platform()
    {
        // Without a menu of its own the application gets "About Avalonia". The platform appends
        // Services, Hide, Show All and Quit to this menu, so a Quit here would be the second one.
        var menu = NativeMenu.GetMenu(Application.Current!);

        Assert.NotNull(menu);
        var items = menu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();
        Assert.Equal(["About LAN Messenger", "Settings…"], items.Select(i => i.Header));
        Assert.All(items, item => Assert.True(item.HasClickHandlers, "macOS greys out an item without a handler"));
        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Meta), items[1].Gesture);
    }

    [AvaloniaFact]
    public void About_from_the_menu_bar_opens_only_once()
    {
        var window = new MainWindow();
        window.Show();

        window.ShowAbout();
        window.ShowAbout();
        Dispatcher.UIThread.RunJobs();

        Assert.IsType<AboutWindow>(Assert.Single(window.OwnedWindows));
        window.OwnedWindows.Single().Close();
        window.Close();
    }
}

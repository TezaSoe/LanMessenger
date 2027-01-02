using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using Xunit;

namespace LanMessenger.App.Tests;

public class AboutWindowTests
{
    private static AboutWindow Show(Action<AboutWindow>? prepare = null)
    {
        var window = new AboutWindow();
        prepare?.Invoke(window);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void AssertNothingIsCutOff(AboutWindow window)
    {
        var scroll = window.FindControl<ScrollViewer>("AboutScroll")!;
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.5,
            $"text {scroll.Extent.Height}, room {scroll.Viewport.Height}");
        var link = window.FindControl<Button>("RepositoryLink")!;
        var bottom = link.TranslatePoint(new Point(0, link.Bounds.Height), window)!.Value.Y;
        Assert.True(bottom <= window.ClientSize.Height, $"link ends at {bottom}, window {window.ClientSize.Height}");
    }

    [AvaloniaFact]
    public void Everything_is_visible_without_scrolling_also_after_an_update_check()
    {
        var window = Show();
        AssertNothingIsCutOff(window);
        var before = window.ClientSize.Height;

        ((AboutViewModel)window.DataContext!).UpdateMessage = "Could not check for updates: " +
            string.Join(' ', Enumerable.Repeat("the server could not be reached", 12));
        Dispatcher.UIThread.RunJobs();

        Assert.True(window.ClientSize.Height > before, "the window should grow with a longer message");
        AssertNothingIsCutOff(window);
        window.Close();
    }

    [AvaloniaFact]
    public void On_a_low_screen_it_stops_growing_and_scrolls()
    {
        var window = Show(w => w.MaxHeight = 300);

        Assert.True(window.ClientSize.Height <= 300, $"height {window.ClientSize.Height}");
        var scroll = window.FindControl<ScrollViewer>("AboutScroll")!;
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        window.Close();
    }

    [AvaloniaFact]
    public void The_limit_leaves_room_on_the_screen()
    {
        var window = new AboutWindow();
        var screen = window.Screens.Primary!;

        window.LimitHeightTo(screen);

        Assert.True(window.MaxHeight < screen.WorkingArea.Height / screen.Scaling);
        Assert.True(window.MaxHeight >= 200);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LanMessenger.App.Views;
using LanMessenger.Core;
using Xunit;

namespace LanMessenger.App.Tests;

public class SettingsScrollTests
{
    [AvaloniaFact]
    public void The_scroll_bar_does_not_cover_the_fields()
    {
        var window = new SettingsWindow(new StubChatService(), new AppSettings()) { Height = 400 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var scroll = window.FindControl<ScrollViewer>("SettingsScroll")!;
        var fields = window.FindControl<StackPanel>("SettingsFields")!;
        var bar = scroll.GetVisualDescendants().OfType<ScrollBar>()
            .Single(b => b.Orientation == Orientation.Vertical && ReferenceEquals(b.TemplatedParent, scroll));
        Assert.True(bar.IsVisible, "the settings should need scrolling at this height");
        Assert.True(bar.Bounds.Width > 0);

        var barLeft = bar.TranslatePoint(default, window)!.Value.X;
        var fieldsRight = fields.TranslatePoint(new Point(fields.Bounds.Width, 0), window)!.Value.X;
        Assert.True(fieldsRight < barLeft, $"fields end at {fieldsRight}, scroll bar starts at {barLeft}");
        Assert.True(barLeft + bar.Bounds.Width <= window.ClientSize.Width + 0.5,
            $"scroll bar ends at {barLeft + bar.Bounds.Width}, window is {window.ClientSize.Width} wide");

        // The tab control cuts off everything outside it.
        var tabs = window.FindControl<TabControl>("SettingsTabs")!;
        var tabsRight = tabs.TranslatePoint(new Point(tabs.Bounds.Width, 0), window)!.Value.X;
        Assert.True(barLeft + bar.Bounds.Width <= tabsRight + 0.5,
            $"scroll bar ends at {barLeft + bar.Bounds.Width}, the tabs at {tabsRight}");
        window.Close();
    }
}

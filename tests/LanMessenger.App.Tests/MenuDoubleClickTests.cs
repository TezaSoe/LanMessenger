using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using LanMessenger.App.Services;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.App.Tests;

public class MenuDoubleClickTests
{
    private readonly FakeTimeProvider _clock = new();
    private readonly List<Action> _later = [];
    private int _shown;

    private MenuDoubleClick Create() => new(() => _shown++, _clock, (action, _) => _later.Add(action));

    private void RunLater()
    {
        foreach (var action in _later)
            action();
        _later.Clear();
    }

    [Fact]
    public void A_menu_that_closes_at_once_is_a_double_click()
    {
        var menu = Create();
        menu.Opened();
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        menu.Closed();
        RunLater();
        Assert.Equal(1, _shown);
    }

    [Fact]
    public void A_menu_that_was_read_first_is_not()
    {
        var menu = Create();
        menu.Opened();
        _clock.Advance(MenuDoubleClick.Limit + TimeSpan.FromMilliseconds(1));
        menu.Closed();
        RunLater();
        Assert.Equal(0, _shown);
    }

    [Fact]
    public void A_quickly_chosen_item_is_not()
    {
        var menu = Create();
        menu.Opened();
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        menu.Closed();
        menu.ItemChosen();
        RunLater();
        Assert.Equal(0, _shown);
    }

    [Fact]
    public void A_menu_that_is_opened_again_is_not()
    {
        var menu = Create();
        menu.Opened();
        menu.Closed();
        menu.Opened();
        RunLater();
        Assert.Equal(0, _shown);
    }

    [AvaloniaFact]
    public void Linux_activation_does_not_claim_a_window_that_is_not_an_X11_one()
    {
        var window = new Window();
        window.Show();
        Assert.False(LinuxWindowActivator.TryActivate(window));
        window.Close();
    }
}

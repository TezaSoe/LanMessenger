using Avalonia.Controls;
using Avalonia.Threading;

namespace LanMessenger.App.Services;

/// <summary>
/// A double-click on the macOS menu bar icon. macOS opens the menu at the first click and reports no
/// click to the app; the second click closes the menu again. So a menu that closes that fast, without a
/// chosen item, was a double-click.
/// </summary>
internal sealed class MenuDoubleClick
{
    /// <summary>The longest time between the two clicks; the macOS default is half a second.</summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(600);

    /// <summary>macOS reports the chosen item after the menu has closed, so wait for it a moment.</summary>
    private static readonly TimeSpan ItemDelay = TimeSpan.FromMilliseconds(150);

    private readonly TimeProvider _clock;
    private readonly Action<Action, TimeSpan> _later;
    private readonly Action _doubleClicked;
    private long? _openedAt;
    private bool _itemChosen;

    internal MenuDoubleClick(Action doubleClicked, TimeProvider? clock = null, Action<Action, TimeSpan>? later = null)
    {
        _doubleClicked = doubleClicked;
        _clock = clock ?? TimeProvider.System;
        _later = later ?? ((action, delay) => DispatcherTimer.RunOnce(action, delay));
    }

    public static void Attach(NativeMenu menu, Action doubleClicked)
    {
        var watcher = new MenuDoubleClick(doubleClicked);
        menu.Opening += (_, _) => watcher.Opened();
        menu.Closed += (_, _) => watcher.Closed();
        foreach (var item in menu.Items.OfType<NativeMenuItem>())
            item.Click += (_, _) => watcher.ItemChosen();
    }

    internal void Opened()
    {
        _openedAt = _clock.GetTimestamp();
        _itemChosen = false;
    }

    internal void ItemChosen() => _itemChosen = true;

    internal void Closed()
    {
        if (_openedAt is not { } openedAt)
            return;
        _openedAt = null;
        if (_clock.GetElapsedTime(openedAt) > Limit)
            return;
        _later(() =>
        {
            // A menu that is open again means the user wants the menu.
            if (!_itemChosen && _openedAt is null)
                _doubleClicked();
        }, ItemDelay);
    }
}

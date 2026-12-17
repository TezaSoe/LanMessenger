using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using LanMessenger.App.ViewModels;

namespace LanMessenger.App.Views;

/// <summary>
/// The one "New messages" popup. It is a thin view over <see cref="NewMessagesViewModel"/>: the view
/// model owns the rows, Open and Dismiss, and the window closes itself when the last row goes.
/// It never opens a conversation itself — the main window handles that on OpenRequested.
/// </summary>
public partial class MessagePopupWindow : Window
{
    private readonly NewMessagesViewModel _model;
    private readonly Window _mainWindow;

    public MessagePopupWindow(NewMessagesViewModel model, Window mainWindow)
    {
        InitializeComponent();
        _model = model;
        _mainWindow = mainWindow;
        DataContext = model;

        model.Rows.CollectionChanged += OnRowsChanged;
        Closed += (_, _) => model.Rows.CollectionChanged -= OnRowsChanged;
        Opened += (_, _) => Place();
        SizeChanged += (_, _) => Place();
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_model.Rows.Count == 0)
            Close();
    }

    /// <summary>
    /// Keeps the popup inside the work area (taskbar excluded) of the screen holding the main window,
    /// or of the primary screen while that window is in the tray, at the bottom-right corner.
    /// Sizes are DIPs but positions are physical pixels, so they are scaled by the screen's DPI factor before clamping — without that, a 125%/150% Windows
    /// display pushed the popup partly off-screen over the taskbar.
    /// </summary>
    private void Place()
    {
        var screen = (_mainWindow.IsVisible ? Screens.ScreenFromWindow(_mainWindow) : null) ?? Screens.Primary;
        if (screen is null)
            return;

        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var widthDip = Bounds.Width > 0 ? Bounds.Width : Width;
        var heightDip = Bounds.Height > 0 ? Bounds.Height : Height;
        if (double.IsNaN(widthDip) || double.IsNaN(heightDip) || widthDip <= 0 || heightDip <= 0)
            return;

        var width = (int)Math.Ceiling(widthDip * scale);
        var height = (int)Math.Ceiling(heightDip * scale);
        var area = screen.WorkingArea;
        const int margin = 24;

        var x = area.Right - width - margin;
        var y = area.Bottom - height - margin;
        x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - width));
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - height));
        Position = new PixelPoint(x, y);
    }
}

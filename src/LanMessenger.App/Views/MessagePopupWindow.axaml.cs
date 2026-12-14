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
    private readonly Window _owner;

    public MessagePopupWindow(NewMessagesViewModel model, Window owner)
    {
        InitializeComponent();
        _model = model;
        _owner = owner;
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

    /// <summary>Keeps the popup in the bottom-right corner as rows come and go.</summary>
    private void Place()
    {
        var screen = Screens.ScreenFromWindow(_owner) ?? Screens.Primary;
        if (screen is null)
            return;
        Position = new PixelPoint(
            screen.WorkingArea.Right - (int)Width - 24,
            screen.WorkingArea.Bottom - (int)Bounds.Height - 24);
    }
}

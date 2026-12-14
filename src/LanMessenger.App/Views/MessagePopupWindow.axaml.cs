using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LanMessenger.Core.Models;

namespace LanMessenger.App.Views;

public partial class MessagePopupWindow : Window
{
    private readonly Window _owner;

    public MessagePopupWindow(ChatMessage message, Window owner)
    {
        InitializeComponent();
        _owner = owner;
        FromText.Text = message.PeerName;
        BodyText.Text = message.Text;
        Opened += (_, _) =>
        {
            var screen = Screens.ScreenFromWindow(owner) ?? Screens.Primary;
            if (screen is null)
                return;
            Position = new PixelPoint(
                screen.WorkingArea.Right - (int)Width - 24,
                screen.WorkingArea.Bottom - (int)Bounds.Height - 24);
        };
    }

    private void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        _owner.Show();
        _owner.WindowState = WindowState.Normal;
        _owner.Activate();
        Close();
    }

    private void OnDismissClick(object? sender, RoutedEventArgs e) => Close();
}

using Avalonia.Controls;
using Avalonia.Platform;
using LanMessenger.App.ViewModels;
using LanMessenger.Core;

namespace LanMessenger.App.Views;

public partial class AboutWindow : Window
{
    public AboutWindow() : this(null)
    {
    }

    public AboutWindow(AppSettings? settings)
    {
        InitializeComponent();
        DataContext = new AboutViewModel(settings);
    }

    /// <summary>Room for the title bar and a small gap, so that the window never reaches the edges.</summary>
    private const double ScreenMargin = 60;

    /// <summary>
    /// The window follows the height of its text. On a screen that is too low it stops here and scrolls.
    /// </summary>
    internal void LimitHeightTo(Screen? screen)
    {
        if (screen is not null)
            MaxHeight = Math.Max(200, screen.WorkingArea.Height / screen.Scaling - ScreenMargin);
    }
}

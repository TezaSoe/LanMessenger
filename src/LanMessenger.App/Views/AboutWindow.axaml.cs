using Avalonia.Controls;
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
}

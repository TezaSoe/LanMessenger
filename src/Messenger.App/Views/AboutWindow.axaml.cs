using Avalonia.Controls;
using Messenger.App.ViewModels;
using Messenger.Core;

namespace Messenger.App.Views;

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

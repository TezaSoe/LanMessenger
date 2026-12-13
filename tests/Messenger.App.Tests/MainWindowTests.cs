using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Messenger.App.Views;
using Xunit;

namespace Messenger.App.Tests;

public class MainWindowTests
{
    [AvaloniaFact]
    public void MainWindow_loads_its_xaml_and_exposes_the_message_list()
    {
        var window = new MainWindow();

        Assert.NotNull(window.Content);
        Assert.NotNull(window.FindControl<ListBox>("MessageList"));
    }
}

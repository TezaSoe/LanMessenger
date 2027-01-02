using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LanMessenger.App.ViewModels;
using LanMessenger.Core;
using Xunit;

namespace LanMessenger.App.Tests;

public class ConnectionNoticeTests
{
    [AvaloniaFact]
    public void A_port_that_stays_taken_after_a_user_switch_is_shown_in_the_status_line()
    {
        var chat = new StubChatService();
        using var vm = new MainViewModel(chat, new AppSettings());

        chat.RaiseConnectionNotice("Offline: port 24701 is used.");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Offline: port 24701 is used.", vm.StatusText);

        chat.RaiseConnectionNotice("");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", vm.StatusText);
    }
}

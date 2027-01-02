using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using Xunit;

namespace LanMessenger.App.Tests;

public class SavedFileRefreshTests
{
    [AvaloniaFact]
    public void A_received_file_deleted_while_its_card_is_open_is_noticed_when_the_user_comes_back()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lanmessenger-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "test");
        var chat = new StubChatService();
        var vm = new MainViewModel(chat, new AppSettings());
        var window = new MainWindow { DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        try
        {
            chat.Join("node-a", "Alice");
            Dispatcher.UIThread.RunJobs();
            vm.SelectedPeer = vm.Peers.Single();
            Dispatcher.UIThread.RunJobs();
            vm.Timeline.Add(new TransferViewModel(chat, Guid.NewGuid(), "notes.txt", "Alice", "node-a", true,
                DateTimeOffset.Now) { State = "completed", SavedPath = path });
            Dispatcher.UIThread.RunJobs();
            Assert.True(Shows("Show in folder"));
            Assert.False(Shows("File not found"));

            vm.SetWindowActive(false);
            File.Delete(path);
            vm.SetWindowActive(true);
            Dispatcher.UIThread.RunJobs();
            Assert.False(Shows("Show in folder"));
            Assert.True(Shows("File not found"));

            vm.SetWindowActive(false);
            File.WriteAllText(path, "restored from the trash");
            vm.SetWindowActive(true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Shows("Show in folder"));
            Assert.False(Shows("File not found"));
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }

        bool Shows(string text) => window.GetVisualDescendants().OfType<Control>().Any(c => c.IsEffectivelyVisible &&
            ((c as TextBlock)?.Text == text || (c as Button)?.Content as string == text));
    }
}

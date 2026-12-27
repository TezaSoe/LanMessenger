using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using Xunit;

namespace LanMessenger.App.Tests;

/// <summary>The "New messages" popup must work while the main window is hidden in the tray.</summary>
public class TrayPopupTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_message_shows_the_popup_while_the_window_is_in_the_tray(bool wasOpenBefore)
    {
        var (app, window, viewModel, chat) = Create();
        if (wasOpenBefore)
        {
            window.Show();
            window.Hide();
        }

        chat.Deliver(Message("Hello"));
        Pump();

        Assert.NotNull(app.Popup);
        Assert.True(app.Popup!.IsVisible);
        Assert.False(window.IsVisible);

        viewModel.NewMessages.Dismiss();
        Assert.Null(app.Popup);
    }

    [AvaloniaFact]
    public void A_file_offer_shows_the_popup_too_and_a_second_one_keeps_it_open()
    {
        var (app, _, viewModel, chat) = Create();

        chat.OfferIncoming(Offer("one.pdf"));
        Pump();
        var popup = app.Popup;
        Assert.NotNull(popup);
        Assert.True(popup!.IsVisible);

        chat.OfferIncoming(Offer("two.pdf"));
        Pump();

        Assert.Same(popup, app.Popup);
        Assert.True(popup.IsVisible);
        Assert.Contains("two.pdf", Assert.Single(viewModel.NewMessages.Rows).LatestText);
        viewModel.NewMessages.Dismiss();
    }

    [AvaloniaFact]
    public void Hiding_the_main_window_leaves_the_popup_open()
    {
        var (app, window, viewModel, chat) = Create();
        window.Show();
        chat.Deliver(Message("first"));
        Pump();
        var popup = app.Popup;
        Assert.NotNull(popup);

        window.Hide();
        chat.Deliver(Message("second"));
        Pump();

        Assert.Same(popup, app.Popup);
        Assert.True(popup!.IsVisible);
        Assert.Equal("second", Assert.Single(viewModel.NewMessages.Rows).LatestText);
        viewModel.NewMessages.Dismiss();
    }

    [AvaloniaFact]
    public void Open_brings_the_window_back_with_the_conversation_of_that_sender()
    {
        var (app, window, viewModel, chat) = Create();
        window.AttachViewModel(viewModel);
        chat.Join("node-2", "Bob");
        window.Show();
        viewModel.SelectedPeer = viewModel.Peers.Single(p => p.NodeId == "node-2");
        window.Hide();
        viewModel.SetWindowActive(false);
        chat.Deliver(Message("Hello"));
        Pump();
        Assert.NotNull(app.Popup);

        viewModel.NewMessages.Rows[0].OpenCommand.Execute(null);
        Pump();

        Assert.True(window.IsVisible);
        Assert.Null(app.Popup);
        Assert.Equal("node-1", viewModel.SelectedPeer?.NodeId);
        Assert.Contains(viewModel.Timeline.OfType<MessageViewModel>(), m => m.Text == "Hello");
    }

    [AvaloniaFact]
    public void Open_goes_to_the_new_message_when_that_conversation_was_scrolled_up()
    {
        var (_, window, viewModel, chat) = Create();
        window.AttachViewModel(viewModel);
        for (var i = 0; i < 40; i++)
            chat.Deliver(Message($"message {i} with enough text to take a row of its own"));
        viewModel.NewMessages.Dismiss();
        window.Show();
        viewModel.SelectedPeer = viewModel.Peers.Single();
        Pump();
        var scroll = window.FindControl<ListBox>("MessageList")!.GetVisualDescendants()
            .OfType<ScrollViewer>().First();
        scroll.Offset = new Vector(0, 0);
        Pump();
        Assert.Equal(0, scroll.Offset.Y);

        window.Hide();
        viewModel.SetWindowActive(false);
        chat.Deliver(Message("the new one"));
        Pump();
        viewModel.NewMessages.Rows[0].OpenCommand.Execute(null);
        Pump();

        Assert.True(window.IsVisible);
        Assert.True(scroll.Offset.Y > 0, "the conversation stayed at the old place");
        Assert.False(window.FindControl<Button>("NewMessagesButton")!.IsVisible);
    }

    private static (App App, MainWindow Window, MainViewModel ViewModel, StubChatService Chat) Create()
    {
        var app = (App)Application.Current!;
        var chat = new StubChatService();
        var viewModel = new MainViewModel(chat, new AppSettings { UserName = "Me" });
        var window = new MainWindow { Width = 700, Height = 480, DataContext = viewModel };
        app.AttachPopup(window, viewModel);
        chat.Join("node-1", "Alice");
        Pump();
        return (app, window, viewModel, chat);
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
        }
    }

    private static ChatMessage Message(string text) => new()
    {
        LocalNodeId = "self",
        PeerNodeId = "node-1",
        PeerName = "Alice",
        Text = text,
        IsIncoming = true
    };

    private static FileOfferDto Offer(string name) => new()
    {
        TransferId = Guid.NewGuid(),
        FromNodeId = "node-1",
        FromName = "Alice",
        Title = name,
        Files = [new FileEntryDto("file-1", name, 10, "", "token")],
        TotalBytes = 10,
        ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30)
    };
}

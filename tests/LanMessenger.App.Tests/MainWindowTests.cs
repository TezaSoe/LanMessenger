using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LanMessenger.App.Services;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core.Models;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Peers;
using LanMessenger.Core.Storage;
using System.Reflection;
using Avalonia.Threading;
using Xunit;

namespace LanMessenger.App.Tests;

public class MainWindowTests
{
    [AvaloniaFact]
    public void MainWindow_loads_its_xaml_and_exposes_the_message_list()
    {
        var window = new MainWindow();

        Assert.NotNull(window.Content);
        Assert.NotNull(window.FindControl<ListBox>("MessageList"));
    }

    [AvaloniaFact]
    public void Application_is_named_LAN_Messenger()
    {
        // The macOS firewall prompt showed "Avalonia Application"; the platform takes this name.
        Assert.Equal("LAN Messenger", Application.Current!.Name);
    }

    [AvaloniaFact]
    public void Running_instance_dialog_names_the_version_and_defaults_to_show_it()
    {
        var window = new RunningInstanceWindow(new LanMessenger.Core.Instance.RunningInstance("0.4.2", 4242));
        window.Show();

        Assert.Contains("0.4.2", window.FindControl<TextBlock>("PromptText")!.Text!);
        Assert.Contains("already running", window.FindControl<TextBlock>("PromptText")!.Text!);
        Assert.True(window.FindControl<Button>("ShowButton")!.IsDefault);
        Assert.Equal(LanMessenger.Core.Instance.InstanceAction.Cancel, window.Action);

        window.FindControl<Button>("ShowButton")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(LanMessenger.Core.Instance.InstanceAction.Show, window.Action);
    }

    [AvaloniaFact]
    public void Running_instance_dialog_can_ask_for_a_restart()
    {
        var window = new RunningInstanceWindow(new LanMessenger.Core.Instance.RunningInstance("0.4.2", 4242));
        window.Show();

        window.FindControl<Button>("RestartButton")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(LanMessenger.Core.Instance.InstanceAction.Restart, window.Action);
    }

    [Fact]
    public void Transfer_progress_updates_the_size_label_and_the_bar()
    {
        var transfer = new LanMessenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "Screenshot.png", "Alice", "peer-1", true, DateTimeOffset.Now)
        {
            TotalBytes = 964_400
        };
        var raised = new List<string?>();
        transfer.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        transfer.BytesTransferred = 482_200;

        // Without the label notification the bar fills while the text stays at "0 B / 964.4 KB".
        Assert.Contains(nameof(LanMessenger.App.ViewModels.TransferViewModel.SizeLabel), raised);
        Assert.Equal(50, Math.Round(transfer.Progress));
        Assert.Equal("470.9 KB / 941.8 KB", transfer.SizeLabel);
    }

    [Fact]
    public void Completed_received_transfer_offers_the_saved_path()
    {
        var launcher = new RecordingLauncher();
        var path = Path.Combine(Path.GetTempPath(), "lanmessenger-tests", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "test");
        try
        {
            var transfer = new LanMessenger.App.ViewModels.TransferViewModel(
                new FakeChat(), Guid.NewGuid(), "notes.txt", "Alice", "peer-1", true, DateTimeOffset.Now, launcher)
            {
                TotalBytes = 1024,
                BytesTransferred = 1024,
                State = "completed",
                SavedPath = path
            };

            Assert.True(transfer.CanShowInFolder);

            transfer.ShowSavedPathInFolderCommand.Execute(null);
            Assert.Equal(transfer.SavedPath, launcher.Revealed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Moved_saved_file_shows_file_not_found_instead_of_show_in_folder()
    {
        var transfer = new LanMessenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "notes.txt", "Alice", "peer-1", true, DateTimeOffset.Now)
        {
            TotalBytes = 1024,
            BytesTransferred = 1024,
            State = "completed",
            SavedPath = "/nonexistent/lanmessenger/notes.txt"
        };

        Assert.False(transfer.CanShowInFolder);
        Assert.True(transfer.SavedFileMissing);
    }

    [Fact]
    public void ToLine_lists_ticked_peers_then_the_selection()
    {
        var vm = new LanMessenger.App.ViewModels.MainViewModel(new FakeChat(), new LanMessenger.Core.AppSettings());

        Assert.Equal("To: (select a peer)", vm.ToLine);

        var bob = new LanMessenger.App.ViewModels.PeerViewModel(new LanMessenger.Core.Models.PeerInfo
        {
            NodeId = "bob", UserName = "Bob", HostName = "bob-host"
        });
        vm.Peers.Add(bob);
        vm.ToggleRecipientCommand.Execute(bob);
        Assert.Equal("To: Bob", vm.ToLine);
    }

    [Fact]
    public void Sender_side_completed_transfer_has_no_open_action()
    {
        var transfer = new LanMessenger.App.ViewModels.TransferViewModel(
            new FakeChat(), Guid.NewGuid(), "notes.txt", "Bob", "peer-1", false, DateTimeOffset.Now)
        {
            TotalBytes = 1024,
            State = "completed",
            SavedPath = null
        };

        Assert.False(transfer.CanShowInFolder);
    }

    [AvaloniaFact]
    public void Reopen_activation_brings_the_hidden_main_window_back()
    {
        // macOS activates the running app instead of starting a second process, so the app must
        // handle its own activation and route it through the same show path as the "Show it" reply.
        var window = new MainWindow();
        window.Show();
        window.Hide();
        Assert.False(window.IsVisible);

        var handle = typeof(App).GetMethod("HandleActivation",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.NotNull(handle);
        handle!.Invoke(null, [Avalonia.Controls.ApplicationLifetimes.ActivationKind.Reopen, window]);

        Assert.True(window.IsVisible);
    }

    [AvaloniaFact]
    public void Reopen_reaches_the_window_through_the_platform_activation_source()
    {
        var window = new MainWindow();
        window.Show();
        window.Hide();
        Assert.False(window.IsVisible);

        var source = new FakeActivationSource();
        using var subscription = App.AttachActivationHandling(window, source);
        Assert.NotNull(subscription);

        source.Raise(ActivationKind.Reopen);

        Assert.True(window.IsVisible);
        Assert.True(source.LeftBackground, "a Dock click must bring the app out of the background too");
    }

    [AvaloniaFact]
    public void Activation_is_taken_from_the_application_feature_not_the_desktop_lifetime()
    {
        // Avalonia 12 exposes IActivatableLifetime as an application feature and the classic desktop
        // lifetime does not implement it: reading it from the lifetime (the old startup code) yields
        // null, so no handler was ever attached and the Dock click did nothing.
        var application = Application.Current!;
        Assert.IsNotAssignableFrom<Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime>(
            application.ApplicationLifetime);
        Assert.Same(App.ActivatableLifetime(application),
            application.TryGetFeature(typeof(Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime)));
        Assert.Equal(App.ActivationSource(application) is not null, App.ActivatableLifetime(application) is not null);
    }

    [AvaloniaFact]
    public void Without_a_platform_activation_source_nothing_is_attached()
    {
        var window = new MainWindow();

        Assert.Null(App.AttachActivationHandling(window, null));
    }

    [AvaloniaFact]
    public void An_incoming_message_is_only_read_while_its_conversation_is_open_and_focused()
    {
        using var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");

        vm.SelectedPeer = vm.Peers.Single();
        chat.Deliver(Incoming("node-a", "hello"));

        // The window is not focused yet: delivered, not read, and the peer keeps its badge.
        Assert.Empty(chat.MarkedRead);
        Assert.Equal(1, vm.Peers.Single().Unread);

        // Focusing the window with the conversation open is when it becomes Read.
        vm.SetWindowActive(true);
        Assert.Equal(["node-a"], chat.MarkedRead);
        Assert.Equal(0, vm.Peers.Single().Unread);

        chat.Deliver(Incoming("node-a", "again"));
        Assert.Equal(2, chat.MarkedRead.Count);

        // A file dialog takes the focus: new arrivals must not be marked read.
        vm.SetWindowActive(false);
        chat.Deliver(Incoming("node-a", "while a dialog is open"));
        Assert.Equal(2, chat.MarkedRead.Count);
    }

    [AvaloniaFact]
    public void A_message_in_another_conversation_is_not_marked_read()
    {
        using var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
        vm.SetWindowActive(true);
        chat.MarkedRead.Clear();

        chat.Deliver(Incoming("node-b", "for Bob only"));

        Assert.Empty(chat.MarkedRead);
        Assert.Equal(1, vm.Peers.Single(p => p.NodeId == "node-b").Unread);
        Assert.Equal(0, vm.Peers.Single(p => p.NodeId == "node-a").Unread);
    }

    [AvaloniaFact]
    public void A_sent_transfer_appears_as_You_in_the_open_conversation()
    {
        using var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");

        chat.OfferTransfer("node-b", "photo.png");

        Assert.Empty(vm.Timeline.OfType<TransferViewModel>());

        var folder = Directory.CreateTempSubdirectory("lanmessenger-sent-preview");
        try
        {
            var image = Path.Combine(folder.FullName, "photo.png");
            File.WriteAllBytes(image, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            chat.OfferTransfer("node-a", "photo.png", image);

            var transfer = Assert.Single(vm.Timeline.OfType<TransferViewModel>());
            Assert.Equal("You", transfer.Sender);
            Assert.Equal(image, transfer.SavedPath);
            Assert.False(transfer.CanShowInFolder, "a sent transfer must not offer Show in folder");
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [AvaloniaFact]
    public void Previewing_an_image_does_not_keep_the_file_open()
    {
        using var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");

        var folder = Directory.CreateTempSubdirectory("lanmessenger-preview-handle");
        try
        {
            var image = Path.Combine(folder.FullName, "photo.png");
            File.WriteAllBytes(image, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            chat.OfferTransfer("node-a", "photo.png", image);
            var transfer = Assert.Single(vm.Timeline.OfType<TransferViewModel>());

            // Deleting right after the preview starts must not hit an open handle: Windows refuses
            // to delete a file another process still has open.
            File.Delete(image);
            Assert.False(File.Exists(image), "the preview kept the image file open");

            // The thumbnail was decoded from memory, so it is still shown after the file is gone.
            PumpUntil(() => transfer.Thumbnail is not null);
            Assert.NotNull(transfer.Thumbnail);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [AvaloniaFact]
    public void Opening_a_conversation_scrolls_to_its_newest_item()
    {
        using var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        for (var i = 0; i < 40; i++)
            chat.Deliver(Incoming("node-a", $"message {i} with enough text to take a row of its own"));

        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();

        var scroll = FindScrollViewer(window);
        Assert.NotNull(scroll);
        Assert.True(scroll!.Offset.Y > 0,
            $"the conversation did not open at the newest message (offset={scroll.Offset.Y}, " +
            $"extent={scroll.Extent.Height}, viewport={scroll.Viewport.Height}, " +
            $"items={window.FindControl<ListBox>("MessageList")!.ItemCount})");
        Assert.False(window.FindControl<Button>("NewMessagesButton")!.IsVisible);
    }

    [AvaloniaFact]
    public void Reading_history_is_not_interrupted_but_offers_a_jump_to_the_newest_message()
    {
        using var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        for (var i = 0; i < 40; i++)
            chat.Deliver(Incoming("node-a", $"message {i} with enough text to take a row of its own"));

        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        var scroll = FindScrollViewer(window)!;
        var indicator = window.FindControl<Button>("NewMessagesButton")!;

        // The user scrolled up to read history.
        scroll.Offset = new Avalonia.Vector(0, 0);
        Pump();
        chat.Deliver(Incoming("node-a", "a brand new message"));
        Pump();

        Assert.Equal(0, scroll.Offset.Y);
        Assert.True(indicator.IsVisible, "no hint that newer messages arrived");

        indicator.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();

        Assert.True(scroll.Offset.Y > 0, "the jump to the newest message did nothing");
        Assert.False(indicator.IsVisible);
    }

    [AvaloniaFact]
    public void Accepting_a_transfer_keeps_the_timeline_at_the_bottom()
    {
        using var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        for (var i = 0; i < 40; i++)
            chat.Deliver(Incoming("node-a", $"message {i} with enough text to take a row of its own"));

        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();

        var scroll = FindScrollViewer(window)!;
        var folder = Directory.CreateTempSubdirectory("lanmessenger-accept-scroll");
        try
        {
            var image = Path.Combine(folder.FullName, "holiday.png");
            File.WriteAllBytes(image, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));

            var offer = chat.OfferIncoming("node-a", "holiday.png");
            Pump();
            var transfer = Assert.Single(vm.Timeline.OfType<TransferViewModel>());
            Assert.True(transfer.IsOfferPending);
            AssertTimelineAtBottom(scroll, "before Accept");

            // Accepting swaps the answer buttons for a progress bar: the item changes height in place.
            transfer.AcceptCommand.Execute(null);
            PumpUntil(() => !transfer.IsOfferPending);
            Pump();
            AssertTimelineAtBottom(scroll, "after Accept");

            chat.Report(offer, "downloading", 512);
            Pump();
            AssertTimelineAtBottom(scroll, "during the download");

            // Completion adds the thumbnail, so the item grows while the newest row is on screen.
            chat.Report(offer, "completed", 4096, image);
            PumpUntil(() => transfer.Thumbnail is not null);
            Pump();
            AssertTimelineAtBottom(scroll, "after completion with a thumbnail");
            Assert.Single(vm.Timeline.OfType<TransferViewModel>());
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static void AssertTimelineAtBottom(Avalonia.Controls.ScrollViewer scroll, string step)
    {
        var maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        Assert.True(Math.Abs(scroll.Offset.Y - maxOffset) <= 2,
            $"the timeline jumped at {step}: offset={scroll.Offset.Y}, max={maxOffset}, " +
            $"extent={scroll.Extent.Height}, viewport={scroll.Viewport.Height}");
    }

    [Fact]
    public void The_timeline_follows_new_items_only_from_near_the_bottom()
    {
        Assert.True(TimelineScrollPolicy.ShouldFollow(1000, 2000, 1000));
        Assert.True(TimelineScrollPolicy.ShouldFollow(960, 2000, 1000));
        Assert.False(TimelineScrollPolicy.ShouldFollow(900, 2000, 1000));
        Assert.True(TimelineScrollPolicy.ShouldFollow(0, 400, 1000), "content shorter than the view is at the bottom");
    }

    // ---- "New messages" popup -------------------------------------------------------------

    [AvaloniaFact]
    public void One_row_per_sender_newest_first_and_a_new_message_updates_that_row()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");

        chat.Deliver(Incoming("node-b", "b-one"));
        Assert.True(vm.NewMessages.IsSimpleLayout);
        Assert.Equal("New message", vm.NewMessages.Title);

        chat.Deliver(Incoming("node-a", "a-one"));
        Assert.True(vm.NewMessages.IsListLayout);
        Assert.Equal("New messages (2)", vm.NewMessages.Title);
        Assert.Equal(["node-a", "node-b"], vm.NewMessages.Rows.Select(r => r.NodeId));

        chat.Deliver(Incoming("node-b", "b-two"));
        Assert.Equal(2, vm.NewMessages.Rows.Count);
        Assert.Equal(["node-b", "node-a"], vm.NewMessages.Rows.Select(r => r.NodeId));
        Assert.Equal(2, vm.NewMessages.Rows[0].Count);
        Assert.Equal("2 new messages", vm.NewMessages.Rows[0].Summary);
        Assert.Equal("b-two", vm.NewMessages.Rows[0].LatestText);
        Assert.Equal("Alice", vm.NewMessages.Rows[1].Sender);
    }

    [AvaloniaFact]
    public void Open_selects_that_sender_switches_conversation_and_marks_it_read()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        chat.Deliver(Incoming("node-a", "a-one"));
        chat.Deliver(Incoming("node-b", "b-one"));

        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
        PumpUntil(() => vm.SelectedPeer?.NodeId == "node-a");

        var row = vm.NewMessages.Rows.Single(r => r.NodeId == "node-b");
        row.OpenCommand.Execute(null);

        Assert.Equal("node-b", vm.SelectedPeer?.NodeId);
        Assert.Equal(0, vm.Peers.Single(p => p.NodeId == "node-b").Unread);
        Assert.Contains("node-b", chat.MarkedRead);
        Assert.Equal(["node-a"], vm.NewMessages.Rows.Select(r => r.NodeId));
    }

    [AvaloniaFact]
    public void Dismiss_all_closes_the_popup_and_keeps_the_unread_badges()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        chat.Deliver(Incoming("node-a", "a-one"));
        chat.Deliver(Incoming("node-b", "b-one"));

        vm.NewMessages.DismissAllCommand.Execute(null);

        Assert.Empty(vm.NewMessages.Rows);
        Assert.Equal(1, vm.Peers.Single(p => p.NodeId == "node-a").Unread);
        Assert.Equal(1, vm.Peers.Single(p => p.NodeId == "node-b").Unread);
        Assert.Empty(chat.MarkedRead);
    }

    [AvaloniaFact]
    public void No_popup_when_that_conversation_is_open_in_the_active_window()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.SelectedPeer is not null);
        vm.SetWindowActive(true);

        chat.Deliver(Incoming("node-a", "hello"));

        Assert.Empty(vm.NewMessages.Rows);
        Assert.Equal(0, vm.Peers.Single().Unread);
    }

    [AvaloniaFact]
    public void A_popup_row_goes_when_the_conversation_is_read_and_the_last_one_closes_the_popup()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        chat.Deliver(Incoming("node-a", "a-one"));
        chat.Deliver(Incoming("node-b", "b-one"));
        Assert.Equal(2, vm.NewMessages.Rows.Count);

        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
        vm.SetWindowActive(true);

        Assert.Equal(["node-b"], vm.NewMessages.Rows.Select(r => r.NodeId));

        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-b");
        PumpUntil(() => vm.NewMessages.Rows.Count == 0);

        Assert.Empty(vm.NewMessages.Rows);
        Assert.Equal(0, vm.Peers.Single(p => p.NodeId == "node-b").Unread);
    }

    [AvaloniaFact]
    public void The_popup_setting_off_keeps_rows_from_ever_appearing()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        chat.Settings.ShowMessagePopups = false;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");

        chat.Deliver(Incoming("node-a", "hello"));

        Assert.Empty(vm.NewMessages.Rows);
        Assert.Equal(1, vm.Peers.Single().Unread);
    }

    [AvaloniaFact]
    public void An_incoming_file_offer_badges_the_sender_and_posts_a_popup_row()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");

        chat.OfferIncoming("node-a", "holiday.png");

        Assert.Equal(1, vm.Peers.Single().Unread);
        var row = Assert.Single(vm.NewMessages.Rows);
        Assert.Equal("node-a", row.NodeId);
        Assert.Equal("Alice", row.Sender);
        Assert.Equal("📎 holiday.png", row.LatestText);
        Assert.Equal(1, row.Count);
    }

    [AvaloniaFact]
    public void An_incoming_folder_offer_names_the_folder_in_its_popup_row()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");

        chat.OfferIncoming("node-a", "Photos", folder: true);

        Assert.Equal(1, vm.Peers.Single().Unread);
        Assert.Equal("📁 Photos", Assert.Single(vm.NewMessages.Rows).LatestText);
    }

    [AvaloniaFact]
    public void No_offer_popup_when_that_conversation_is_open_in_the_active_window()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.SelectedPeer is not null);
        vm.SetWindowActive(true);

        chat.OfferIncoming("node-a", "holiday.png");

        Assert.Empty(vm.NewMessages.Rows);
        Assert.Equal(0, vm.Peers.Single().Unread);
        Assert.Single(vm.Timeline.OfType<TransferViewModel>());
    }

    [AvaloniaFact]
    public void The_popup_setting_off_keeps_offer_rows_from_appearing()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        chat.Settings.ShowMessagePopups = false;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");

        chat.OfferIncoming("node-a", "holiday.png");

        Assert.Empty(vm.NewMessages.Rows);
        Assert.Equal(1, vm.Peers.Single().Unread);
    }

    [AvaloniaFact]
    public void The_popup_window_lists_one_open_button_per_sender()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        chat.Deliver(Incoming("node-b", "b-one"));
        chat.Deliver(Incoming("node-a", "a-one"));

        var popup = new MessagePopupWindow(vm.NewMessages, new MainWindow());
        popup.Show();

        Assert.Equal("New messages (2)", popup.Title);
        Assert.Equal(2, popup.GetVisualDescendants().OfType<Button>()
            .Count(b => b.Content as string == "Open" && b.IsEffectivelyVisible));
    }

    // ---- Recipients and staged attachments ------------------------------------------------

    [AvaloniaFact]
    public void Recipients_are_the_ticked_peers_or_the_open_conversation_never_both()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");

        Assert.Equal("To: (select a peer)", vm.ToLine);

        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
        Assert.Equal(["node-a"], vm.Recipients.Select(p => p.NodeId));
        Assert.Equal("To: Alice", vm.ToLine);

        vm.ToggleRecipientCommand.Execute(vm.Peers.Single(p => p.NodeId == "node-b"));
        Assert.Equal(["node-b"], vm.Recipients.Select(p => p.NodeId));
        Assert.Equal("To: Bob", vm.ToLine);

        vm.ToggleRecipientCommand.Execute(vm.Peers.Single(p => p.NodeId == "node-a"));
        Assert.Equal(["node-a", "node-b"], vm.Recipients.Select(p => p.NodeId).OrderBy(n => n));
        Assert.Equal("To: Alice, Bob", vm.ToLine);
    }

    [AvaloniaFact]
    public void Conversation_history_gets_Today_and_Yesterday_separators_with_HH_mm_times()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var today = DateTime.Today;
        var newerAt = new DateTimeOffset(today.AddHours(9).AddMinutes(41), TimeZoneInfo.Local.GetUtcOffset(today));
        chat.Deliver(new ChatMessage
        {
            LocalNodeId = "me", PeerNodeId = "node-a", PeerName = "Alice", Text = "older",
            TimestampUtc = newerAt.AddDays(-1), State = MessageState.Read, IsIncoming = true
        });
        chat.Deliver(new ChatMessage
        {
            LocalNodeId = "me", PeerNodeId = "node-a", PeerName = "Alice", Text = "newest",
            TimestampUtc = newerAt, State = MessageState.Read, IsIncoming = true
        });

        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single();

        var separators = vm.Timeline.OfType<DateSeparatorViewModel>().Select(s => s.Label).ToList();
        Assert.Equal(["Yesterday", "Today"], separators);
        var newest = vm.Timeline.OfType<MessageViewModel>().Last();
        Assert.Equal("09:41", newest.Time);
    }

    [AvaloniaFact]
    public void Copying_one_message_gives_its_text_and_several_give_name_time_lines()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var first = new MessageViewModel(new ChatMessage
        {
            LocalNodeId = "me", PeerNodeId = "node-a", PeerName = "Alice", Text = "Hello",
            TimestampUtc = new DateTimeOffset(2026, 12, 14, 9, 5, 0, TimeSpan.Zero),
            State = MessageState.Read, IsIncoming = true
        }, chat);
        var second = new MessageViewModel(new ChatMessage
        {
            LocalNodeId = "me", PeerNodeId = "node-a", PeerName = "Alice", Text = "Second",
            TimestampUtc = new DateTimeOffset(2026, 12, 14, 9, 6, 0, TimeSpan.Zero),
            State = MessageState.Sent
        }, chat);

        Assert.Equal("Hello", MainViewModel.ClipboardText([first]));
        Assert.Equal(
            $"Alice {first.Time}: Hello{Environment.NewLine}You {second.Time}: Second",
            MainViewModel.ClipboardText([first, second]));
        Assert.Equal("", MainViewModel.ClipboardText([]));
    }

    [AvaloniaFact]
    public void Ticking_a_peer_checkbox_directly_refreshes_the_To_line()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var peer = vm.Peers.Single();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        // The To: checkbox writes IsSelected directly (two-way binding), not the toggle command.
        peer.IsSelected = true;

        Assert.Contains(nameof(MainViewModel.ToLine), changed);
        Assert.Equal("To: Alice", vm.ToLine);

        peer.IsSelected = false;
        Assert.Equal("To: (select a peer)", vm.ToLine);
    }

    [AvaloniaFact]
    public void Picked_files_are_staged_as_removable_chips_and_sent_only_on_send()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single();
        var file = Path.GetTempFileName();
        try
        {
            Assert.False(vm.SendCommand.CanExecute(null));

            vm.StagePaths([file]);
            Assert.True(vm.HasPendingAttachments);
            Assert.True(vm.SendCommand.CanExecute(null));
            Assert.Equal(0, chat.OfferedFiles.Count);

            vm.SendCommand.Execute(null);
            Assert.Equal([file], chat.OfferedFiles.Select(f => f.Path));
            Assert.False(vm.HasPendingAttachments);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [AvaloniaFact]
    public void Staged_chips_are_parked_per_conversation_and_restored_on_return()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.Join("node-b", "Bob");
        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
        var file = Path.GetTempFileName();
        try
        {
            vm.StagePaths([file]);

            vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-b");
            Assert.False(vm.HasPendingAttachments);

            vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
            Assert.True(vm.HasPendingAttachments);
            Assert.Equal(file, vm.PendingAttachments.Single().Path);

            vm.RemoveAttachmentCommand.Execute(vm.PendingAttachments.Single());
            Assert.False(vm.HasPendingAttachments);
            vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-b");
            vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
            Assert.False(vm.HasPendingAttachments);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [AvaloniaFact]
    public void A_transfer_card_carries_its_local_time_beside_the_state()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.OfferIncoming("node-a", "holiday.png");

        var card = Assert.Single(vm.Transfers);
        Assert.Matches(@"^\d{2}:\d{2}$", card.Time);
        Assert.True((DateTimeOffset.Now - card.Timestamp).Duration() < TimeSpan.FromMinutes(1));
    }

    [AvaloniaFact]
    public void Download_samples_show_a_percentage_with_a_fixed_width()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var offer = chat.OfferIncoming("node-a", "photo.jpg");

        chat.Report(offer, "downloading", 1024);

        var card = Assert.Single(vm.Transfers);
        Assert.Equal("25%", card.PercentLabel);
        Assert.EndsWith("/ 4 KB", card.SizeLabel);
    }

    [AvaloniaFact]
    public void Rapid_download_samples_are_coalesced_and_the_last_one_still_lands()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var offer = chat.OfferIncoming("node-a", "big.bin");

        for (var i = 1; i <= 8; i++)
            chat.Report(offer, "downloading", i * 256);
        chat.Report(offer, "downloading", 4096);

        var card = Assert.Single(vm.Transfers);
        PumpUntil(() => card.BytesTransferred == 4096);
        Assert.Equal(4096, card.BytesTransferred);
    }

    [AvaloniaFact]
    public void A_decline_arriving_after_the_sender_cancelled_does_not_overwrite_the_card()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var offer = chat.OfferIncoming("node-a", "pull-back.png");

        chat.Report(offer, "cancelledBySender");
        chat.Report(offer, "declined");

        Assert.Equal("Cancelled by the sender", Assert.Single(vm.Transfers).StateLabel);
    }

    [AvaloniaFact]
    public void Pasted_paths_keep_their_originals_and_two_files_with_one_name_both_stay()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        var root = Directory.CreateTempSubdirectory("lm-paste-");
        try
        {
            var first = Path.Combine(root.FullName, "one", "note.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            File.WriteAllText(first, "hello");

            var album = Path.Combine(root.FullName, "album");
            Directory.CreateDirectory(album);
            File.WriteAllText(Path.Combine(album, "a.jpg"), "img");

            vm.StagePaths([first, album]);
            Assert.Equal([first, album], vm.PendingAttachments.Select(c => c.Path));
            Assert.Equal("hello", File.ReadAllText(first));
            Assert.True(Directory.Exists(album));

            // A second file with the same name from another folder is a separate attachment.
            var second = Path.Combine(root.FullName, "two", "note.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(second)!);
            File.WriteAllText(second, "other");
            vm.StagePaths([second]);
            Assert.Equal([first, album, second], vm.PendingAttachments.Select(c => c.Path));
            Assert.Equal("other", File.ReadAllText(second));

            // Removing a chip only drops the attachment: the user's file is never moved or deleted.
            vm.RemoveAttachmentCommand.Execute(vm.PendingAttachments[0]);
            Assert.Equal(2, vm.PendingAttachments.Count);
            Assert.Equal("hello", File.ReadAllText(first));
        }
        finally
        {
            root.Delete(true);
            vm.Dispose();
        }
    }

    [AvaloniaFact]
    public void From_and_To_dates_show_only_the_chosen_days_and_bound_paging()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var today = DateTime.Today;
        var yesterday = today.AddDays(-1);

        chat.Deliver(At(yesterday.AddHours(9), "yesterday"));
        chat.Deliver(At(today.AddHours(8), "today"));
        chat.Deliver(At(today.AddDays(-6), "a week ago"));
        chat.AddTransfer(new TransferRecord
        {
            Id = Guid.NewGuid(), PeerNodeId = "node-a", PeerName = "Alice", Title = "old.bin",
            State = "completed", TimestampUnixMs = new DateTimeOffset(today.AddDays(-6)).ToUnixTimeMilliseconds(),
            IsIncoming = true, TotalBytes = 10, BytesTransferred = 10
        });
        chat.AddTransfer(new TransferRecord
        {
            Id = Guid.NewGuid(), PeerNodeId = "node-a", PeerName = "Alice", Title = "today.bin",
            State = "completed", TimestampUnixMs = new DateTimeOffset(today.AddHours(9)).ToUnixTimeMilliseconds(),
            IsIncoming = true, TotalBytes = 10, BytesTransferred = 10
        });

        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.Messages.Count == 3 && vm.Transfers.Count == 2);

        vm.RangeFrom = new DateTimeOffset(yesterday);
        vm.RangeTo = new DateTimeOffset(today);
        vm.ApplyRangeCommand.Execute(null);
        PumpUntil(() => vm.Messages.Count == 2);

        Assert.Equal(["yesterday", "today"], vm.Messages.Select(m => m.Text));
        Assert.Equal(["today.bin"], vm.Timeline.OfType<TransferViewModel>().Select(t => t.Title));
        Assert.False(vm.LoadOlderAsync().GetAwaiter().GetResult());

        vm.ClearRangeCommand.Execute(null);
        PumpUntil(() => vm.Messages.Count == 3);
        Assert.Equal(2, vm.Timeline.OfType<TransferViewModel>().Count());
    }

    [AvaloniaFact]
    public void The_card_keeps_its_height_while_the_percentage_moves()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        var offer = chat.OfferIncoming("node-a", "photo.jpg");
        var window = CreateWindow(vm);
        Pump();

        var card = window.GetVisualDescendants().OfType<Border>()
            .First(b => b.DataContext is TransferViewModel && b.Classes.Contains("card"));
        var before = card.Bounds.Height;

        chat.Report(offer, "downloading", 512);
        Pump();
        var middle = card.Bounds.Height;

        chat.Report(offer, "downloading", 3686);
        Pump();
        var after = card.Bounds.Height;

        Assert.True(before > 0);
        Assert.Equal(before, middle);
        Assert.Equal(before, after);
    }

    [AvaloniaFact]
    public void A_rebuilt_declined_card_shows_declined_and_offers_no_buttons()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        chat.AddTransfer(new TransferRecord
        {
            Id = Guid.NewGuid(), PeerNodeId = "node-a", PeerName = "Alice", Title = "not-wanted.png",
            State = "declined", TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsIncoming = true, TotalBytes = 100, BytesTransferred = 0
        });

        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.Timeline.OfType<TransferViewModel>().Any());

        var card = Assert.Single(vm.Timeline.OfType<TransferViewModel>());
        Assert.Equal("Declined", card.StateLabel);
        Assert.False(card.IsOfferPending);
        Assert.False(card.CanCancel);
    }

    private static ChatMessage At(DateTime local, string text) => new()
    {
        LocalNodeId = "self", PeerNodeId = "node-a", PeerName = "Alice", Text = text,
        TimestampUtc = new DateTimeOffset(local), State = MessageState.Read, IsIncoming = true
    };

    private static MainViewModel CreateViewModel(RecordingChat chat) => new(chat, new AppSettings());


    [AvaloniaFact]
    public void A_restored_incoming_offer_shows_Accept_and_Reject()
    {
        var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        // The row the restart put back: the service holds it, the store still says "offered".
        var id = Guid.NewGuid();
        chat.AddTransfer(new TransferRecord
        {
            Id = id, LocalNodeId = "self", PeerNodeId = "node-a", PeerName = "Alice",
            Title = "restored.png", State = "offered", TotalBytes = 4096,
            IsIncoming = true, TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        chat.HeldTransfers.Add(id);
        vm.SelectedPeer = null;
        Pump();
        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.Timeline.OfType<TransferViewModel>().Any());

        var card = Assert.Single(vm.Timeline.OfType<TransferViewModel>());
        Assert.Equal("Waiting for your answer", card.StateLabel);
        Assert.True(FindContentButton(window, "Accept")?.IsVisible ?? false);
        Assert.True(FindContentButton(window, "Reject")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);
    }

    [AvaloniaFact]
    public void An_interrupted_download_shows_Failed_with_Resume()
    {
        var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        var id = Guid.NewGuid();
        chat.AddTransfer(new TransferRecord
        {
            Id = id, LocalNodeId = "self", PeerNodeId = "node-a", PeerName = "Alice",
            // RestoreAsync rewrote the row: the download became failed with the reason.
            Title = "big.bin", State = "failed", Error = "Interrupted by a restart",
            TotalBytes = 4096, BytesTransferred = 1024,
            IsIncoming = true, TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        chat.HeldTransfers.Add(id);
        vm.SelectedPeer = null;
        Pump();
        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.Timeline.OfType<TransferViewModel>().Any());

        var card = Assert.Single(vm.Timeline.OfType<TransferViewModel>());
        Assert.Equal("Failed", card.StateLabel);
        Assert.Equal("Interrupted by a restart", card.Error);
        Assert.True(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);
        Assert.False(FindContentButton(window, "Accept")?.IsVisible ?? false);
    }

    [AvaloniaFact]
    public void A_restored_outgoing_offer_shows_Offered_and_Cancel()
    {
        var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        var id = Guid.NewGuid();
        chat.AddTransfer(new TransferRecord
        {
            Id = id, LocalNodeId = "self", PeerNodeId = "node-a", PeerName = "Alice",
            Title = "offer.zip", State = "offered", TotalBytes = 4096,
            IsIncoming = false, TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        chat.HeldTransfers.Add(id);
        vm.SelectedPeer = null;
        Pump();
        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.Timeline.OfType<TransferViewModel>().Any());

        var card = Assert.Single(vm.Timeline.OfType<TransferViewModel>());
        Assert.Equal("Offered", card.StateLabel);
        Assert.True(FindButton(window, "TransferCancelOutgoingButton")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);
    }

    [AvaloniaFact]
    public void An_old_row_without_file_rows_shows_No_longer_available_and_no_button()
    {
        var chat = new RecordingChat();
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        // v1.0.0 row: the service did not restore it, so it is not held.
        chat.AddTransfer(new TransferRecord
        {
            Id = Guid.NewGuid(), LocalNodeId = "self", PeerNodeId = "node-a", PeerName = "Alice",
            Title = "old.bin", State = "offered", TotalBytes = 4096,
            IsIncoming = true, TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        vm.SelectedPeer = null;
        Pump();
        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.Timeline.OfType<TransferViewModel>().Any());

        var card = Assert.Single(vm.Timeline.OfType<TransferViewModel>());
        Assert.Equal("No longer available", card.StateLabel);
        Assert.False(FindContentButton(window, "Accept")?.IsVisible ?? false);
        Assert.False(FindContentButton(window, "Reject")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferCancelButton")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);
    }

    [AvaloniaFact]
    public void Emoji_insert_at_caret_replace_selection_and_undo_as_one_step()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        var window = CreateWindow(vm);
        var box = window.FindControl<TextBox>("ComposeBox")!;

        box.Text = "Hello world";
        box.CaretIndex = 5;
        MainWindow.InsertEmojiAtCaret(box, "😀");
        Assert.Equal("Hello😀 world", box.Text);
        Assert.Equal(7, box.CaretIndex);
        Assert.True(box.CanUndo);
        box.Undo();
        Assert.Equal("Hello world", box.Text);

        box.Text = "Hello world";
        box.SelectionStart = 0;
        box.SelectionEnd = 5;
        MainWindow.InsertEmojiAtCaret(box, "👨‍👩‍👧‍👦");
        Assert.Equal("👨‍👩‍👧‍👦 world", box.Text);
        Assert.Equal("👨‍👩‍👧‍👦".Length, box.CaretIndex);
        box.Undo();
        Assert.Equal("Hello world", box.Text);
    }

    [AvaloniaFact]
    public void Emoji_picker_buttons_insert_into_the_compose_box()
    {
        var data = Directory.CreateTempSubdirectory("lm-emoji-");
        try
        {
            var chat = new RecordingChat();
            using var _ = chat;
            var vm = CreateViewModel(chat);
            var window = new MainWindow(dataFolder: data.FullName) { Width = 900, Height = 600, DataContext = vm };
            window.AttachViewModel(vm);
            window.Show();
            Pump();
            var box = window.FindControl<TextBox>("ComposeBox")!;
            box.Text = "Hi ";
            box.CaretIndex = 3;
            var emojiButton = window.FindControl<Button>("EmojiButton")!;
            var flyout = Assert.IsType<Flyout>(emojiButton.Flyout);
            flyout.ShowAt(emojiButton);
            Pump();
            var border = Assert.IsType<Border>(flyout.Content);
            var scroll = Assert.IsType<ScrollViewer>(border.Child);
            var picker = Assert.IsType<StackPanel>(scroll.Content);
            var firstRow = picker.Children.OfType<StackPanel>().FirstOrDefault();
            Assert.NotNull(firstRow);
            var wrap = Assert.IsType<WrapPanel>(Assert.Single(firstRow!.Children));
            var firstEmoji = wrap.Children.OfType<Button>().FirstOrDefault();
            Assert.NotNull(firstEmoji);
            var before = box.Text;
            // Clicking a catalog button inserts its emoji and leaves the flyout open.
            firstEmoji!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            var glyph = Assert.IsType<string>(firstEmoji.Content);
            Assert.Equal(before + glyph, box.Text);
            Assert.True(flyout.IsOpen);
            Assert.Equal(box.CaretIndex, before.Length + glyph.Length);
            flyout.Hide();
        }
        finally
        {
            data.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task Emoji_go_through_send_search_and_export_unchanged()
    {
        var chat = new RecordingChat { SaveSentMessages = true };
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();

        const string text = "Hi 👨‍👩‍👧‍👦 and 🇩🇪 and 👍🏽!";
        vm.ComposeText = text;
        await vm.SendCommand.ExecuteAsync(null);
        Pump();
        Assert.Equal("", vm.ComposeText);
        var sent = Assert.Single(vm.Timeline.OfType<MessageViewModel>());
        Assert.Equal(text, sent.Text);

        vm.SearchText = "👨‍👩‍👧‍👦";
        await vm.SearchCommand.ExecuteAsync(null);
        Pump();
        var hit = Assert.Single(vm.Timeline.OfType<MessageViewModel>());
        Assert.Equal(text, hit.Text);

        var export = await vm.BuildExportAsync(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1),
            csv: true);
        Assert.Contains(text, export);
        var plain = await vm.BuildExportAsync(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1),
            csv: false);
        Assert.Contains(text, plain);
    }

    [AvaloniaFact]
    public async Task Status_dots_follow_peers_self_and_settings()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();

        Assert.Equal("Active", vm.SelfStatusName);
        Assert.Equal("Active", vm.SelectedPeer.StatusName);
        Assert.Equal("Active", vm.ConversationStatusName);

        chat.UpdatePeerStatus("node-a", LanMessenger.Core.Presence.PresenceStatus.Busy);
        Pump();
        Assert.Equal("Busy", vm.SelectedPeer.StatusName);
        Assert.Equal("Busy", vm.ConversationStatusName);
        Assert.False(ReferenceEquals(vm.SelfStatusBrush, vm.SelectedPeer.StatusBrush));

        await vm.SetSelfPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode.Idle);
        Pump();
        Assert.Equal(LanMessenger.Core.Presence.PresenceMode.Idle, chat.PresenceMode);
        Assert.Equal("Idle", vm.SelfStatusName);
        var button = window.FindControl<Button>("SelfStatusButton")!;
        Assert.Equal("Idle", Avalonia.Automation.AutomationProperties.GetName(button));

        chat.UpdatePeerStatus("node-a", LanMessenger.Core.Presence.PresenceStatus.Active);
        Pump();
        Assert.Equal("Active", vm.ConversationStatusName);

        // The settings window's status choice writes the same setting and clears a header pick.
        await vm.SetSelfPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode.Busy);
        var settings = new SettingsViewModel(chat, chat.Settings, null);
        settings.PresenceMode = "Automatic";
        Assert.True(await settings.SaveAsync());
        Pump();
        Assert.Equal(LanMessenger.Core.Presence.PresenceMode.Automatic, chat.PresenceMode);
        Assert.Equal("Active", vm.SelfStatusName);
    }

    [AvaloniaFact]
    public async Task The_empty_conversation_text_goes_away_with_the_first_sent_message()
    {
        var chat = new RecordingChat { SaveSentMessages = true };
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        // What the view shows: the value at the last notification, not the value when it is read now.
        var shown = vm.ShowEmptyConversation;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ShowEmptyConversation))
                shown = vm.ShowEmptyConversation;
        };
        Assert.True(shown);

        vm.ComposeText = "hello";
        await vm.SendCommand.ExecuteAsync(null);
        Pump();

        Assert.Single(vm.Timeline.OfType<MessageViewModel>());
        Assert.False(shown, "the text must not stay beside the first message");
    }

    [AvaloniaFact]
    public async Task A_peer_that_leaves_takes_its_conversation_from_the_screen()
    {
        var chat = new RecordingChat { SaveSentMessages = true };
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        vm.ComposeText = "hello";
        await vm.SendCommand.ExecuteAsync(null);
        Pump();
        Assert.NotEmpty(vm.Timeline);
        Assert.False(vm.ShowPickPeer);

        vm.SelectedPeer = null;
        Pump();

        Assert.Empty(vm.Timeline);
        Assert.Empty(vm.Messages);
        Assert.True(vm.ShowPickPeer);
    }

    [AvaloniaFact]
    public void The_menu_beside_the_own_name_sets_the_status()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        var window = CreateWindow(vm);
        var button = window.FindControl<Button>("SelfStatusButton")!;
        // Menu items only react to clicks inside a menu; in a plain flyout they were dead.
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Equal("Automatic,Active,Busy,Idle", string.Join(',', items.Select(i => i.Header)));

        items[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Pump();

        Assert.Equal(LanMessenger.Core.Presence.PresenceMode.Busy, chat.PresenceMode);
        Assert.Equal("Busy", vm.SelfStatusName);
    }

    [AvaloniaFact]
    public void Escape_in_the_message_box_closes_the_emoji_picker()
    {
        var data = Directory.CreateTempSubdirectory("lm-emoji-");
        try
        {
            var chat = new RecordingChat();
            using var _ = chat;
            var vm = CreateViewModel(chat);
            var window = new MainWindow(dataFolder: data.FullName) { Width = 900, Height = 600, DataContext = vm };
            window.AttachViewModel(vm);
            window.Show();
            Pump();
            var button = window.FindControl<Button>("EmojiButton")!;
            var box = window.FindControl<TextBox>("ComposeBox")!;
            button.Flyout!.ShowAt(button);
            Pump();
            Assert.True(button.Flyout.IsOpen);

            box.RaiseEvent(new Avalonia.Input.KeyEventArgs
            {
                RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                Key = Avalonia.Input.Key.Escape,
                Source = box
            });
            Pump();

            Assert.False(button.Flyout.IsOpen);
        }
        finally
        {
            data.Delete(true);
        }
    }

    [AvaloniaFact]
    public void The_peer_dot_stays_visible_beside_a_long_name_and_an_unread_badge()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        var window = new MainWindow { Width = 820, Height = 560, DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        Pump();
        // Nobody is selected, so there is nobody whose status the title could show.
        Assert.False(window.FindControl<Avalonia.Controls.Shapes.Ellipse>("ConversationStatusDot")!.IsVisible);

        chat.Join("node-a", new string('W', 120));
        Pump();
        vm.Peers.Single().Unread = 120;
        Pump();

        var dot = Assert.Single(window.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>(),
            e => e.Classes.Contains("peerStatus"));
        var right = dot.TranslatePoint(new Point(dot.Bounds.Width, 0), window)!.Value.X;
        Assert.True(dot.Bounds.Width >= 10);
        // The peer list is 270 wide and the badge needs at least 20 of it.
        Assert.True(right <= 250, $"the dot ends at {right}");
    }

    [AvaloniaFact]
    public void Very_long_self_name_keeps_the_status_dot_in_view()
    {
        var chat = new RecordingChat(new string('W', 120));
        using var _ = chat;
        var vm = CreateViewModel(chat);
        var window = new MainWindow { Width = 820, Height = 560, DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        Pump();
        var name = window.FindControl<TextBlock>("SelfNameText")!;
        var button = window.FindControl<Button>("SelfStatusButton")!;
        Assert.True(name.Bounds.Width > 0);
        Assert.True(name.Bounds.Width <= 191);
        Assert.True(button.Bounds.Width > 0);
        Assert.True(button.Bounds.Height > 0);
        var nameOrigin = name.TranslatePoint(new Point(0, 0), window);
        var buttonOrigin = button.TranslatePoint(new Point(0, 0), window);
        Assert.NotNull(nameOrigin);
        Assert.NotNull(buttonOrigin);
        Assert.True(buttonOrigin!.Value.X + button.Bounds.Width <= window.ClientSize.Width);
        Assert.True(buttonOrigin.Value.X >= nameOrigin!.Value.X + name.Bounds.Width - 1);
        var ellipse = button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().FirstOrDefault();
        Assert.NotNull(ellipse);
        Assert.True(ellipse!.Bounds.Width > 0 && ellipse.Bounds.Height > 0);
    }

    [AvaloniaFact]
    public void Header_and_compose_row_fit_at_the_minimum_width_820()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = new MainWindow { Width = 820, Height = 560, DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        Pump();
        vm.SelectedPeer = vm.Peers.Single();
        Pump();

        var box = window.FindControl<TextBox>("ComposeBox")!;
        var emoji = window.FindControl<Button>("EmojiButton")!;
        var send = window.FindControl<Button>("SendButton")!;
        var boxOrigin = box.TranslatePoint(new Point(0, 0), window)!.Value;
        var emojiOrigin = emoji.TranslatePoint(new Point(0, 0), window)!.Value;
        var sendOrigin = send.TranslatePoint(new Point(0, 0), window)!.Value;

        Assert.True(box.Bounds.Width >= 120, $"message box width {box.Bounds.Width}");
        Assert.True(send.Bounds.Width >= 72, $"send button width {send.Bounds.Width}");
        Assert.True(emoji.Bounds.Width >= 30, $"emoji button width {emoji.Bounds.Width}");
        Assert.True(boxOrigin.X >= 0);
        Assert.True(boxOrigin.X + box.Bounds.Width <= emojiOrigin.X + 1);
        Assert.True(emojiOrigin.X + emoji.Bounds.Width <= sendOrigin.X + 1);
        Assert.True(sendOrigin.X + send.Bounds.Width <= window.ClientSize.Width + 1);
        Assert.True(sendOrigin.Y + send.Bounds.Height <= window.ClientSize.Height + 1);

        // The header with self name, status, search, and actions also stays inside the window.
        foreach (var name in new[] { "SelfNameText", "SelfStatusButton", "SearchBox", "SettingsButton" })
            if (window.FindControl<Control>(name) is { IsVisible: true } control)
            {
                var origin = control.TranslatePoint(new Point(0, 0), window);
                Assert.NotNull(origin);
                Assert.True(origin!.Value.X >= -1);
                Assert.True(origin.Value.X + control.Bounds.Width <= window.ClientSize.Width + 1,
                    $"{name} overflows the header");
            }
    }

    private static MainWindow CreateWindow(MainViewModel vm)
    {
        // The layout has to fit with the search rows open, too.
        vm.IsSearchPanelOpen = true;
        var window = new MainWindow { Width = 700, Height = 480, DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        Pump();
        return window;
    }

    private static Avalonia.Controls.ScrollViewer? FindScrollViewer(MainWindow window) =>
        window.FindControl<ListBox>("MessageList")?.GetVisualDescendants()
            .OfType<Avalonia.Controls.ScrollViewer>().FirstOrDefault();

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>Pumps the dispatcher until the condition holds (the background decode is a Task.Run).</summary>
    private static void PumpUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            Pump();
            Thread.Sleep(10);
        }
        Pump();
    }

    private static ChatMessage Incoming(string peerNodeId, string text) => new()
    {
        LocalNodeId = "self",
        PeerNodeId = peerNodeId,
        PeerName = peerNodeId,
        Text = text,
        IsIncoming = true,
        State = MessageState.Delivered
    };

    /// <summary>
    /// A chat service for the window and view-model tests: it records the read receipts it is asked
    /// to send and lets a test play peers, incoming messages and transfers.
    /// </summary>
    [AvaloniaFact]
    public void Transfer_card_shows_the_right_buttons_in_every_incoming_state()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        var offer = chat.OfferIncoming("node-a", "buttons.png");
        Pump();

        var card = Assert.Single(vm.Transfers);

        // Offered: Accept and Reject, no Cancel and no Resume.
        Assert.True(FindContentButton(window, "Accept")?.IsVisible ?? false);
        Assert.True(FindContentButton(window, "Reject")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferCancelButton")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);

        // Connecting (accepted, download not started yet): only Cancel.
        chat.Report(offer, "accepted", 0);
        Pump();
        Assert.False(FindContentButton(window, "Accept")?.IsVisible ?? false);
        Assert.False(FindContentButton(window, "Reject")?.IsVisible ?? false);
        Assert.True(FindButton(window, "TransferCancelButton")!.IsVisible);

        chat.Report(offer, "downloading", 1024);
        Pump();

        // Downloading: only Cancel.
        Assert.False(FindContentButton(window, "Accept")?.IsVisible ?? false);
        Assert.False(FindContentButton(window, "Reject")?.IsVisible ?? false);
        Assert.True(FindButton(window, "TransferCancelButton")!.IsVisible);
        Assert.False(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);

        chat.Report(offer, "cancelled", 1024);
        Pump();

        // Self-cancelled: Resume, no Cancel.
        Assert.False(FindButton(window, "TransferCancelButton")?.IsVisible ?? false);
        Assert.True(FindButton(window, "TransferResumeButton")!.IsVisible);

        chat.Report(offer, "cancelledBySender", 0);
        Pump();

        // Cancelled by the sender: no buttons at all, and the card stays final.
        Assert.False(FindButton(window, "TransferCancelButton")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);
        Assert.Equal("Cancelled by the sender", card.StateLabel);

        chat.Report(offer, "downloading", 2048);
        Pump();
        Assert.Equal("Cancelled by the sender", card.StateLabel);
    }

    [AvaloniaFact]
    public void Outgoing_card_shows_Cancel_while_offered_and_downloading_and_clicking_it_finalises()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var window = CreateWindow(vm);
        vm.SelectedPeer = vm.Peers.Single();
        Pump();
        chat.OfferTransfer("node-a", "pull-back.png");
        Pump();

        var card = Assert.Single(vm.Transfers);
        var cancelButton = FindButton(window, "TransferCancelOutgoingButton");
        Assert.NotNull(cancelButton);
        Assert.True(cancelButton!.IsVisible);

        chat.Report(new LanMessenger.Core.Hubs.TransferProgress
        {
            TransferId = card.TransferId,
            PeerName = "Alice",
            PeerNodeId = "node-a",
            IsIncoming = false,
            FileName = "pull-back.png",
            State = "downloading",
            BytesTransferred = 512,
            TotalBytes = 1024
        }, "downloading", 512);
        Pump();
        Assert.True(FindButton(window, "TransferCancelOutgoingButton")!.IsVisible);

        var outgoingCancel = FindButton(window, "TransferCancelOutgoingButton");
        Assert.NotNull(outgoingCancel);
        ClickButton(window, outgoingCancel!);
        PumpUntil(() => card.State == "cancelled");

        Assert.Equal("Cancelled", card.StateLabel);
        Assert.False(FindButton(window, "TransferCancelOutgoingButton")?.IsVisible ?? false);
    }

    private static Button? FindButton(MainWindow window, string name) =>
        window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name);

    /// <summary>Clicks a rendered button with real headless mouse input, so OnClick runs and the
    /// bound command executes — the way a user clicks.</summary>
    private static void ClickButton(Window window, Button button)
    {
        var topLeft = button.PointToScreen(default);
        var size = button.Bounds.Size;
        var point = new Point(topLeft.X + size.Width / 2, topLeft.Y + size.Height / 2);
        window.MouseMove(point);
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
    }

    private static Button? FindContentButton(MainWindow window, string content) =>
        window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
            (b.Content as string) == content && b.IsVisible);

    // ---- Pasted files and clipboard images --------------------------------------------------

    private static MainViewModel ViewModelIn(RecordingChat chat, string dataFolder) =>
        new(chat, new AppSettings(), dataFolder: dataFolder);

    [Fact]
    public void A_clipboard_image_becomes_a_png_chip_in_the_pasted_folder()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var root = Directory.CreateTempSubdirectory("lm-pasted-");
        var vm = ViewModelIn(chat, root.FullName);
        try
        {
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 7, 7 };
            var at = new DateTimeOffset(2026, 12, 15, 14, 32, 10, TimeSpan.Zero);
            vm.AddPastedImageAsync(png, at).GetAwaiter().GetResult();

            var chip = Assert.Single(vm.PendingAttachments);
            Assert.Equal(PastedImageStore.ForDataFolder(root.FullName), Path.GetDirectoryName(chip.Path));
            Assert.Equal("Pasted image 2026-12-15 143210.png", Path.GetFileName(chip.Path));
            Assert.Equal(png, File.ReadAllBytes(chip.Path));

            // The PNG only belongs to the chip: removing the chip takes it, never anything else.
            vm.RemoveAttachmentCommand.Execute(chip);
            Assert.False(File.Exists(chip.Path));
            Assert.Empty(vm.PendingAttachments);
        }
        finally
        {
            vm.Dispose();
            root.Delete(true);
        }
    }

    [Fact]
    public void A_second_image_pasted_in_the_same_second_gets_its_own_name()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var root = Directory.CreateTempSubdirectory("lm-pasted-");
        var vm = ViewModelIn(chat, root.FullName);
        try
        {
            var at = new DateTimeOffset(2026, 12, 15, 14, 32, 10, TimeSpan.Zero);
            vm.AddPastedImageAsync([1], at).GetAwaiter().GetResult();
            vm.AddPastedImageAsync([2], at).GetAwaiter().GetResult();

            Assert.Equal(2, vm.PendingAttachments.Count);
            Assert.NotEqual(vm.PendingAttachments[0].Path, vm.PendingAttachments[1].Path);
            Assert.Equal("Pasted image 2026-12-15 143210 (2).png",
                Path.GetFileName(vm.PendingAttachments[1].Path));
            Assert.Equal([1], File.ReadAllBytes(vm.PendingAttachments[0].Path));
            Assert.Equal([2], File.ReadAllBytes(vm.PendingAttachments[1].Path));
        }
        finally
        {
            vm.Dispose();
            root.Delete(true);
        }
    }

    [Fact]
    public void The_cleanup_removes_only_old_unreferenced_pngs_inside_the_pasted_folder()
    {
        var root = Directory.CreateTempSubdirectory("lm-clean-");
        try
        {
            var folder = PastedImageStore.ForDataFolder(root.FullName);
            Directory.CreateDirectory(folder);
            var old = Path.Combine(folder, "Pasted image 2026-01-01 090000.png");
            var oldKept = Path.Combine(folder, "Pasted image 2026-01-02 090000.png");
            var recent = Path.Combine(folder, "Pasted image 2026-12-14 090000.png");
            var outsider = Path.Combine(root.FullName, "Pasted image 2026-01-01 090000.png");
            foreach (var path in new[] { old, oldKept, recent, outsider })
                File.WriteAllBytes(path, [1, 2, 3]);

            var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
            foreach (var path in new[] { old, oldKept, outsider })
                File.SetLastWriteTimeUtc(path, now.AddDays(-40).UtcDateTime);

            var removed = PastedImageStore.Cleanup(folder, now, [oldKept]);

            Assert.Equal(1, removed);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(oldKept));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(outsider));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void Files_win_over_text_and_text_wins_over_an_image()
    {
        Assert.Equal(ClipboardPaste.Kind.Files, ClipboardPaste.Decide(hasFiles: true, "hello", hasImage: true));
        // Copied spreadsheet text often sits next to a picture and must still paste as text.
        Assert.Equal(ClipboardPaste.Kind.Text, ClipboardPaste.Decide(hasFiles: false, "hello", hasImage: true));
        Assert.Equal(ClipboardPaste.Kind.Image, ClipboardPaste.Decide(hasFiles: false, "", hasImage: true));
        Assert.Equal(ClipboardPaste.Kind.Image, ClipboardPaste.Decide(hasFiles: false, "   ", hasImage: true));
        Assert.Equal(ClipboardPaste.Kind.Nothing, ClipboardPaste.Decide(hasFiles: false, null, hasImage: false));
    }

    [Fact]
    public void Text_that_names_existing_paths_attaches_them_and_other_text_does_not()
    {
        var root = Directory.CreateTempSubdirectory("lm-paths-");
        try
        {
            var first = Path.Combine(root.FullName, "one.txt");
            var second = Path.Combine(root.FullName, "two.txt");
            File.WriteAllText(first, "1");
            File.WriteAllText(second, "2");

            var listed = $"\"{first}\"\n{second}\n{Path.Combine(root.FullName, "missing.txt")}";
            Assert.Equal([first, second], ClipboardPaste.ExistingPaths(listed));
            Assert.Empty(ClipboardPaste.ExistingPaths("just a sentence"));
            Assert.Empty(ClipboardPaste.ExistingPaths("   "));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task A_file_gone_at_send_is_named_in_the_status_line()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        chat.MissingSources.Add("note.txt");
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-a");
        try
        {
            await vm.SendFilesAsync([Path.Combine(Path.GetTempPath(), "note.txt")]);
            Assert.Equal("note.txt was moved or deleted before it was sent.", vm.StatusText);
        }
        finally
        {
            vm.Dispose();
        }
    }

    private sealed class RecordingChat : IChatService, IDisposable
    {
        public RecordingChat(string selfName = "Me")
        {
            Self = new PeerInfo
            {
                NodeId = "self",
                UserName = selfName,
                HostName = "host",
                AppVersion = "1.0"
            };
        }

        public PeerInfo Self { get; private set; }

        public PeerRegistry Peers { get; } = new() { Self = null };

        public AppSettings Settings { get; private set; } = new();

        public LanMessenger.Core.Presence.PresenceMode? PresenceMode { get; private set; }

        public event EventHandler? SelfStatusChanged;

        public void RaiseSelfStatus(LanMessenger.Core.Presence.PresenceStatus status)
        {
            Self = Self with { Status = status };
            SelfStatusChanged?.Invoke(this, EventArgs.Empty);
        }

        private readonly Dictionary<string, PeerInfo> _knownPeers = [];

        public void UpdatePeerStatus(string nodeId, LanMessenger.Core.Presence.PresenceStatus status)
        {
            var peer = _knownPeers.TryGetValue(nodeId, out var known)
                ? known
                : new PeerInfo { NodeId = nodeId, UserName = nodeId, HostName = nodeId };
            peer = peer with { Status = status };
            _knownPeers[nodeId] = peer;
            PeerChanged?.Invoke(this, new PeerChange(peer, Removed: false, IsNew: false));
        }

        public List<string> MarkedRead { get; } = [];

        public List<(string Peer, string Path)> OfferedFiles { get; } = [];

        /// <summary>Names the fake offer reports as gone at send time.</summary>
        public List<string> MissingSources { get; } = [];

        public event EventHandler<PeerChange>? PeerChanged;
        public event EventHandler<ChatMessage>? MessageReceived;
#pragma warning disable CS0067 // The interface requires them; these tests never raise these two.
        public event EventHandler<MessageStateChanged>? MessageStateChanged;
        public event EventHandler<FileOfferDto>? FileOfferReceived;
#pragma warning restore CS0067
        public event EventHandler<TransferProgress>? TransferProgressChanged;

        public void Join(string nodeId, string userName)
        {
            var peer = new PeerInfo
            {
                NodeId = nodeId,
                UserName = userName,
                HostName = nodeId,
                AppVersion = "1.0",
                LastSeenUtc = DateTimeOffset.UtcNow
            };
            _knownPeers[nodeId] = peer;
            PeerChanged?.Invoke(this, new PeerChange(peer, Removed: false, IsNew: true));
        }

        public void Deliver(ChatMessage message)
        {
            _history.Add(message);
            MessageReceived?.Invoke(this, message);
        }

        public void OfferTransfer(string peerNodeId, string fileName, string? localPath = null) =>
            TransferProgressChanged?.Invoke(this, new TransferProgress
            {
                TransferId = Guid.NewGuid(),
                PeerName = "tayzarsoe",
                PeerNodeId = peerNodeId,
                IsIncoming = false,
                FileName = fileName,
                State = "offered",
                TotalBytes = 1024,
                LocalPath = localPath
            });

        public TransferProgress OfferIncoming(string peerNodeId, string fileName, bool folder = false)
        {
            var transfer = new TransferProgress
            {
                TransferId = Guid.NewGuid(),
                PeerName = "Alice",
                PeerNodeId = peerNodeId,
                IsIncoming = true,
                FileName = fileName,
                State = "offered",
                TotalBytes = 4096
            };
            FileOfferReceived?.Invoke(this, new FileOfferDto
            {
                TransferId = transfer.TransferId,
                FromNodeId = peerNodeId,
                FromName = "Alice",
                Title = fileName,
                Files = folder
                    ? [new FileEntryDto("f1", $"{fileName}/photo.jpg", transfer.TotalBytes, "", "")]
                    : [],
                TotalBytes = transfer.TotalBytes
            });
            return transfer;
        }

        public void Report(TransferProgress transfer, string state, long bytesTransferred = 0,
            string? localPath = null) =>
            TransferProgressChanged?.Invoke(this, transfer with
            {
                State = state,
                BytesTransferred = bytesTransferred,
                LocalPath = localPath ?? transfer.LocalPath
            });

        public Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>(
                _history.Where(m => m.PeerNodeId == peerNodeId).ToList());

        private readonly List<ChatMessage> _history = [];

        public Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(string peerNodeId,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TransferRecord>>(
                Transfers.Where(t => t.PeerNodeId == peerNodeId).OrderBy(t => t.TimestampUnixMs).ToList());

        public Task<IReadOnlyList<ChatMessage>> GetConversationRangeAsync(string peerNodeId, DateTimeOffset from,
            DateTimeOffset to, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>(
                _history.Where(m => m.PeerNodeId == peerNodeId && m.TimestampUtc >= from && m.TimestampUtc <= to)
                    .OrderBy(m => m.TimestampUtc).ToList());

        public Task<IReadOnlyList<TransferRecord>> GetTransferRangeAsync(string peerNodeId, DateTimeOffset fromUtc,
            DateTimeOffset toUtcExclusive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TransferRecord>>(
                Transfers.Where(t => t.PeerNodeId == peerNodeId &&
                                      t.TimestampUnixMs >= fromUtc.ToUnixTimeMilliseconds() &&
                                      t.TimestampUnixMs < toUtcExclusive.ToUnixTimeMilliseconds())
                    .OrderBy(t => t.TimestampUnixMs).ToList());

        public void AddTransfer(TransferRecord record) => Transfers.Add(record);

        public List<TransferRecord> Transfers { get; } = [];

        public HashSet<Guid> HeldTransfers { get; } = [];

        public bool IsTransferHeld(Guid transferId) => HeldTransfers.Contains(transferId);

        public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default)
        {
            MarkedRead.Add(peerNodeId);
            return Task.CompletedTask;
        }

        public bool SaveSentMessages { get; set; }

        public Task<IReadOnlyList<ChatMessage>> SendTextAsync(IEnumerable<string> peerNodeIds, string text,
            CancellationToken ct = default, DateTimeOffset? sentUtc = null)
        {
            if (!SaveSentMessages)
                return Task.FromResult<IReadOnlyList<ChatMessage>>([]);
            var sent = peerNodeIds.Select(peerNodeId => new ChatMessage
            {
                Id = Guid.NewGuid(),
                LocalNodeId = Self.NodeId,
                PeerNodeId = peerNodeId,
                PeerName = Peers.Find(peerNodeId)?.UserName ?? peerNodeId,
                Text = text,
                TimestampUtc = sentUtc ?? DateTimeOffset.UtcNow,
                State = MessageState.Delivered,
                IsIncoming = false
            }).ToList();
            _history.AddRange(sent);
            return Task.FromResult<IReadOnlyList<ChatMessage>>(sent);
        }

        public Task<IReadOnlyList<ChatMessage>> SearchMessagesAsync(string query, string? peerNodeId = null,
            int limit = 200, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>(
                _history.Where(m => (peerNodeId is null || m.PeerNodeId == peerNodeId) &&
                                    m.Text.Contains(query, StringComparison.Ordinal))
                    .OrderByDescending(m => m.TimestampUtc).Take(limit).ToList());

        public Task<IReadOnlyList<ChatMessage>> GetConversationPageAsync(string peerNodeId, DateTimeOffset before,
            int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ChatMessage>>(
            _history.Where(m => m.PeerNodeId == peerNodeId && m.TimestampUtc < before)
                .OrderByDescending(m => m.TimestampUtc).Take(limit).OrderBy(m => m.TimestampUtc).ToList());

        public Task<IReadOnlyList<FileOfferDto>> SendFilesAsync(IEnumerable<string> peerNodeIds,
            IEnumerable<string> paths, CancellationToken ct = default, DateTimeOffset? createdUtc = null,
            Action<string>? onMissingSource = null)
        {
            foreach (var peer in peerNodeIds)
                foreach (var path in paths)
                    OfferedFiles.Add((peer, path));
            foreach (var name in MissingSources)
                onMissingSource?.Invoke(name);
            return Task.FromResult<IReadOnlyList<FileOfferDto>>([]);
        }

        public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public void CancelTransfer(Guid transferId) { }
        public Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
        {
            Settings = settings;
            return SetPresenceModeAsync(settings.PresenceMode, ct);
        }

        public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode,
            CancellationToken ct = default)
        {
            PresenceMode = mode;
            var status = mode switch
            {
                LanMessenger.Core.Presence.PresenceMode.Busy => LanMessenger.Core.Presence.PresenceStatus.Busy,
                LanMessenger.Core.Presence.PresenceMode.Idle => LanMessenger.Core.Presence.PresenceStatus.Idle,
                _ => LanMessenger.Core.Presence.PresenceStatus.Active
            };
            Self = Self with { Status = status };
            SelfStatusChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }

    private sealed class FakeActivationSource : LanMessenger.App.Services.IActivationSource
    {
        private readonly List<Action<ActivationKind>> _handlers = [];

        public bool LeftBackground { get; private set; }

        public IDisposable Subscribe(Action<ActivationKind> onActivated)
        {
            _handlers.Add(onActivated);
            return new Unsubscribe(() => _handlers.Remove(onActivated));
        }

        public bool TryLeaveBackground()
        {
            LeftBackground = true;
            return true;
        }

        public void Raise(ActivationKind kind)
        {
            foreach (var handler in _handlers.ToList())
                handler(kind);
        }

        private sealed class Unsubscribe(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }

    [Fact]
    public void Executable_is_named_LanMessenger_with_windows_file_metadata()
    {
        var assembly = typeof(App).Assembly;

        Assert.Equal("LanMessenger", assembly.GetName().Name);
        Assert.Equal("LAN Messenger",
            assembly.GetCustomAttribute<System.Reflection.AssemblyProductAttribute>()?.Product);
        Assert.Equal("LAN Messenger",
            assembly.GetCustomAttribute<System.Reflection.AssemblyTitleAttribute>()?.Title);
        Assert.Equal("LAN Messenger",
            assembly.GetCustomAttribute<System.Reflection.AssemblyDescriptionAttribute>()?.Description);
        Assert.False(string.IsNullOrWhiteSpace(
            assembly.GetCustomAttribute<System.Reflection.AssemblyCopyrightAttribute>()?.Copyright));
        Assert.NotNull(assembly.GetName().Version);
    }

    private sealed class RecordingLauncher : LanMessenger.App.Services.IFileLauncher
    {
        public string? Revealed { get; private set; }

        public void ShowInFolder(string path) => Revealed = path;
    }

    private sealed class FakeChat : LanMessenger.Core.Hosting.IChatService
    {
#pragma warning disable CS0067 // the interface requires these events; no test raises them
        public LanMessenger.Core.Models.PeerInfo Self => null!;
        public LanMessenger.Core.Peers.PeerRegistry Peers => null!;
        public LanMessenger.Core.AppSettings Settings => null!;

        public event EventHandler<LanMessenger.Core.Peers.PeerChange>? PeerChanged;
        public event EventHandler<LanMessenger.Core.Models.ChatMessage>? MessageReceived;
        public event EventHandler<LanMessenger.Core.Models.MessageStateChanged>? MessageStateChanged;
        public event EventHandler<LanMessenger.Core.Hubs.FileOfferDto>? FileOfferReceived;
        public event EventHandler<LanMessenger.Core.Hubs.TransferProgress>? TransferProgressChanged;
#pragma warning restore CS0067

        public Task<IReadOnlyList<LanMessenger.Core.Models.ChatMessage>> SendTextAsync(
            IEnumerable<string> peerNodeIds, string text, CancellationToken ct = default,
            DateTimeOffset? sentUtc = null) =>
            Task.FromResult<IReadOnlyList<LanMessenger.Core.Models.ChatMessage>>([]);

        public Task<IReadOnlyList<LanMessenger.Core.Models.ChatMessage>> GetConversationAsync(
            string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LanMessenger.Core.Models.ChatMessage>>([]);

        public Task<IReadOnlyList<LanMessenger.Core.Storage.TransferRecord>> GetTransfersAsync(
            string peerNodeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LanMessenger.Core.Storage.TransferRecord>>([]);

        public bool IsTransferHeld(Guid transferId) => false;

        public Task RetryPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RetryMessageAsync(Guid messageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task RefreshPeersAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkIncomingReadAsync(string peerNodeId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<LanMessenger.Core.Hubs.FileOfferDto>> SendFilesAsync(
            IEnumerable<string> peerNodeIds, IEnumerable<string> paths, CancellationToken ct = default,
            DateTimeOffset? createdUtc = null, Action<string>? onMissingSource = null) =>
            Task.FromResult<IReadOnlyList<LanMessenger.Core.Hubs.FileOfferDto>>([]);

        public Task AcceptFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RejectFileOfferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public void CancelTransfer(Guid transferId) { }
        public Task CancelOutgoingTransferAsync(Guid transferId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveSettingsAsync(LanMessenger.Core.AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetPresenceModeAsync(LanMessenger.Core.Presence.PresenceMode mode, CancellationToken ct = default) => Task.CompletedTask;
    }

    [AvaloniaFact]
    public void Rebuilt_cards_from_saved_rows_offer_no_action_buttons()
    {
        var chat = new RecordingChat();
        using var _ = chat;
        var vm = CreateViewModel(chat);
        chat.Join("node-a", "Alice");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (title, state, incoming) in new[]
                 {
                     ("left-offered.png", "offered", true),
                     ("cut-off.png", "downloading", true),
                     ("restart-lost.png", "accepted", false),
                     ("done.png", "completed", true)
                 })
        {
            chat.AddTransfer(new TransferRecord
            {
                Id = Guid.NewGuid(), PeerNodeId = "node-a", PeerName = "Alice", Title = title,
                State = state, TimestampUnixMs = now, IsIncoming = incoming,
                TotalBytes = 2048, BytesTransferred = state == "completed" ? 2048 : 0
            });
        }

        vm.SelectedPeer = vm.Peers.Single();
        PumpUntil(() => vm.Timeline.OfType<TransferViewModel>().Count() == 4);
        var cards = vm.Timeline.OfType<TransferViewModel>().ToDictionary(t => t.Title);
        Assert.Equal(4, cards.Count);
        Assert.Equal("No longer available", cards["left-offered.png"].StateLabel);
        Assert.Equal("Interrupted", cards["cut-off.png"].StateLabel);
        Assert.Equal("Result unknown", cards["restart-lost.png"].StateLabel);
        Assert.Equal("Completed", cards["done.png"].StateLabel);
        var window = CreateWindow(vm);
        Pump();
        Assert.False(FindContentButton(window, "Accept")?.IsVisible ?? false);
        Assert.False(FindContentButton(window, "Reject")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferCancelButton")?.IsVisible ?? false);
        Assert.False(FindButton(window, "TransferResumeButton")?.IsVisible ?? false);
    }
}

public class AppExitTests
{
    [AvaloniaFact]
    public async Task Exit_command_runs_the_graceful_shutdown_sequence_once_before_closing_the_lifetime()
    {
        var app = new App();
        var steps = new List<string>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifetimeCloseCalls = 0;

        app.ExitActionOverride = () => lifetimeCloseCalls++;
        app.ShutdownWorkOverride = () =>
        {
            steps.Add("stop discovery");
            steps.Add("stop hub");
            return gate.Task;
        };

        try
        {
            app.ExitApplication();
            app.ExitApplication(); // a second request (menu + tray + OS) must coalesce, not run twice

            Assert.NotNull(app.ShutdownTask);
            Assert.False(app.ShutdownTask!.IsCompleted);
            Assert.Equal(0, lifetimeCloseCalls);

            gate.SetResult();
            await app.ShutdownTask;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(["stop discovery", "stop hub"], steps);
            Assert.True(app.ShutdownComplete);
            Assert.Equal(1, lifetimeCloseCalls);
        }
        finally
        {
            app.ExitActionOverride = null;
            app.ShutdownWorkOverride = null;
        }
    }
}

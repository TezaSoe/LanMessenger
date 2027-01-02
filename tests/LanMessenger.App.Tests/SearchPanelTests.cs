using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using Xunit;

namespace LanMessenger.App.Tests;

public class SearchPanelTests
{
    private readonly StubChatService _chat = new();

    /// <summary>Most tests here start with the rows open; a new user starts with them folded.</summary>
    public SearchPanelTests() => _chat.Settings.ShowSearchPanel = true;

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private MainViewModel Create(string name = "Alice")
    {
        var vm = new MainViewModel(_chat, _chat.Settings);
        _chat.Join("node-a", name);
        _chat.Join("node-b", "Bob");
        Pump();
        vm.SelectedPeer = Peer(vm, "node-a");
        Pump();
        return vm;
    }

    private static PeerViewModel Peer(MainViewModel vm, string id) => vm.Peers.Single(p => p.NodeId == id);

    private static MainWindow Show(MainViewModel vm, int width = 1020)
    {
        var window = new MainWindow { DataContext = vm, Width = width, Height = 600 };
        window.AttachViewModel(vm);
        window.Show();
        Pump();
        return window;
    }

    private static Rect BoundsIn(Window window, string name)
    {
        var control = window.FindControl<Control>(name)!;
        return new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    }

    [AvaloniaFact]
    public void The_arrow_folds_both_rows_and_the_title_and_the_typing_line_stay()
    {
        var vm = Create();
        var window = Show(vm);
        var panel = window.FindControl<StackPanel>("SearchPanel")!;
        Assert.True(panel.IsVisible);
        Assert.All(new[] { "SearchBox", "RangeFromPicker", "RangeToPicker" },
            name => Assert.Contains(panel, window.FindControl<Control>(name)!.GetVisualAncestors()));
        var listHeight = window.FindControl<ListBox>("MessageList")!.Bounds.Height;

        window.FindControl<Button>("SearchPanelButton")!.Command!.Execute(null);
        _chat.RaiseTyping("node-a", true);
        Pump();

        Assert.False(panel.IsVisible);
        Assert.True(window.FindControl<Control>("ArrowFolded")!.IsVisible);
        Assert.False(window.FindControl<Control>("ArrowOpen")!.IsVisible);
        Assert.True(window.FindControl<TextBlock>("ConversationTitleText")!.IsEffectivelyVisible);
        Assert.True(window.FindControl<TextBlock>("TypingLine")!.IsEffectivelyVisible);
        // Ends the 5-second timer of the real clock, which would outlive this test.
        _chat.RaiseTyping("node-a", false);
        Assert.True(window.FindControl<ListBox>("MessageList")!.Bounds.Height > listHeight + 60,
            "the conversation should get the room");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void The_arrow_button_is_raised_in_both_themes(string theme)
    {
        var window = Show(Create());
        window.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        Pump();

        var button = window.FindControl<Button>("SearchPanelButton")!;
        var face = button.GetVisualDescendants().OfType<ContentPresenter>().First();
        Assert.IsAssignableFrom<IGradientBrush>(face.Background);
        Assert.NotNull(face.BorderBrush);
        Assert.True(face.BoxShadow.Count > 0, "it should have a shadow");
        Assert.True(button.Bounds.Width >= 38 && button.Bounds.Height >= 28, $"size {button.Bounds}");
        window.Close();
    }

    [AvaloniaFact]
    public void The_box_for_all_conversations_is_below_the_search_and_the_dates()
    {
        var window = Show(Create(), 820);

        var box = BoundsIn(window, "AllConversationsBox");
        Assert.True(box.Top >= BoundsIn(window, "SearchBox").Bottom);
        Assert.True(box.Top >= BoundsIn(window, "RangeFromPicker").Bottom);
        Assert.True(box.Right <= window.ClientSize.Width, $"box {box}");
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_user_starts_with_the_search_folded()
    {
        var vm = new MainViewModel(_chat, new AppSettings());
        var window = Show(vm);

        Assert.False(window.FindControl<StackPanel>("SearchPanel")!.IsVisible);
        Assert.True(window.FindControl<Control>("ArrowFolded")!.IsVisible);
        Assert.True(window.FindControl<Button>("SearchPanelButton")!.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void The_state_is_the_same_for_every_peer_and_at_the_next_start()
    {
        var saved = new List<bool>();
        _chat.Saved = settings => saved.Add(settings.ShowSearchPanel);
        var vm = Create();
        vm.ToggleSearchPanelCommand.Execute(null);
        vm.SelectedPeer = Peer(vm, "node-b");
        Pump();

        Assert.False(vm.IsSearchPanelOpen);
        Assert.Equal([false], saved);
        Assert.False(new MainViewModel(_chat, _chat.Settings).IsSearchPanelOpen);

        vm.ToggleSearchPanelCommand.Execute(null);
        Assert.Equal([false, true], saved);
    }

    [Fact]
    public async Task An_older_settings_file_starts_with_the_panel_folded_and_the_choice_is_saved()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lanmessenger-panel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(folder, "settings.json"),
                """{ "SettingsVersion": 2, "UserName": "Ada" }""", ct);
            var store = new JsonSettingsStore(folder);
            var settings = await store.LoadAsync(ct);
            Assert.False(settings.ShowSearchPanel);

            settings.ShowSearchPanel = true;
            // The Settings window saves a clone, which must keep the choice.
            await store.SaveAsync(settings.Clone(), ct);

            Assert.True((await store.LoadAsync(ct)).ShowSearchPanel);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task A_mark_beside_the_folded_arrow_names_the_active_filter()
    {
        var vm = Create();
        vm.RangeFrom = vm.RangeTo = DateTimeOffset.Now;
        await vm.ApplyRangeCommand.ExecuteAsync(null);
        Pump();
        Assert.False(vm.ShowFilterMark, "the open panel shows the filter itself");

        vm.ToggleSearchPanelCommand.Execute(null);
        Assert.True(vm.ShowFilterMark);
        Assert.Equal("Date filter active", vm.FilterMark);

        vm.SearchText = "hello";
        Assert.Equal("Date filter active", vm.FilterMark);
        await vm.SearchCommand.ExecuteAsync(null);
        Pump();
        Assert.Equal("Search and date filter active", vm.FilterMark);

        await vm.ClearSearchCommand.ExecuteAsync(null);
        Pump();
        Assert.Equal("Date filter active", vm.FilterMark);
        Assert.Equal("", vm.SearchText);

        await vm.ClearRangeCommand.ExecuteAsync(null);
        Pump();
        Assert.False(vm.ShowFilterMark);

        vm.SearchText = "hello";
        await vm.SearchCommand.ExecuteAsync(null);
        Pump();
        Assert.Equal("Search active", vm.FilterMark);
        vm.ClearSearchCommand.Execute(null);
        Pump();
        Assert.False(vm.ShowFilterMark);
    }

    private void AddMessage(string peer, string text, int daysAgo) => _chat.AddHistory(Message(peer, text, daysAgo));

    private static ChatMessage Message(string peer, string text, int daysAgo) => new()
    {
        Id = Guid.NewGuid(), LocalNodeId = "self", PeerNodeId = peer, PeerName = peer, Text = text,
        IsIncoming = true, TimestampUtc = DateTimeOffset.UtcNow.AddDays(-daysAgo)
    };

    /// <summary>Per peer: a text that matches the search or not, on a day inside the dates or not.</summary>
    private MainViewModel CreateWithFourKinds()
    {
        foreach (var peer in new[] { "node-a", "node-b" })
        {
            AddMessage(peer, $"apple old {peer}", 5);
            AddMessage(peer, $"pear old {peer}", 5);
            AddMessage(peer, $"apple new {peer}", 0);
            AddMessage(peer, $"pear new {peer}", 0);
        }
        return Create();
    }

    private static string[] Texts(MainViewModel vm)
    {
        Pump();
        return vm.Messages.Select(m => m.Text).ToArray();
    }

    private static async Task SearchAsync(MainViewModel vm, string text)
    {
        vm.SearchText = text;
        await vm.SearchCommand.ExecuteAsync(null);
    }

    private static async Task ChooseDayAsync(MainViewModel vm, int daysAgo)
    {
        vm.RangeFrom = vm.RangeTo = DateTimeOffset.Now.AddDays(-daysAgo);
        await vm.ApplyRangeCommand.ExecuteAsync(null);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_and_dates_are_joined_with_and_in_either_order(bool searchFirst)
    {
        var vm = CreateWithFourKinds();
        if (searchFirst)
            await SearchAsync(vm, "apple");
        await ChooseDayAsync(vm, 5);
        if (!searchFirst)
            await SearchAsync(vm, "apple");

        Assert.Equal(["apple old node-a"], Texts(vm));
        Assert.Equal("Search and date filter active", vm.FilterMark);

        // Each Clear ends only its own filter.
        await vm.ClearRangeCommand.ExecuteAsync(null);
        Assert.Equal(["apple old node-a", "apple new node-a"], Texts(vm));
        Assert.Equal("Search active", vm.FilterMark);

        await ChooseDayAsync(vm, 5);
        await vm.ClearSearchCommand.ExecuteAsync(null);
        Assert.Equal(["apple old node-a", "pear old node-a"], Texts(vm));
        Assert.Equal("Date filter active", vm.FilterMark);
    }

    private static void PressApply(MainWindow window)
    {
        window.FindControl<Button>("ApplyRangeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    [AvaloniaFact]
    public async Task One_day_alone_leaves_the_other_side_open()
    {
        var vm = CreateWithFourKinds();
        AddMessage("node-a", "apple oldest node-a", 9);

        vm.RangeFrom = DateTimeOffset.Now.AddDays(-5);
        await vm.ApplyRangeCommand.ExecuteAsync(null);
        Assert.Equal(["apple old node-a", "pear old node-a", "apple new node-a", "pear new node-a"], Texts(vm));
        Assert.Equal("Date filter active", vm.FilterMark);

        vm.RangeFrom = null;
        vm.RangeTo = DateTimeOffset.Now.AddDays(-5);
        await vm.ApplyRangeCommand.ExecuteAsync(null);
        await SearchAsync(vm, "apple");
        Assert.Equal(["apple oldest node-a", "apple old node-a"], Texts(vm).Order(StringComparer.Ordinal).Reverse());

        vm.RangeTo = null;
        await vm.ApplyRangeCommand.ExecuteAsync(null);
        Assert.Equal("Search active", vm.FilterMark);
    }

    [AvaloniaFact]
    public void The_dates_wait_for_apply_and_a_from_after_to_is_an_error_that_changes_nothing()
    {
        var vm = CreateWithFourKinds();
        var window = Show(vm);
        var from = window.FindControl<CalendarDatePicker>("RangeFromPicker")!;
        var to = window.FindControl<CalendarDatePicker>("RangeToPicker")!;
        var error = window.FindControl<TextBlock>("RangeErrorText")!;

        from.SelectedDate = DateTime.Today.AddDays(-1);
        Pump();
        Assert.Equal(4, Texts(vm).Length);
        PressApply(window);
        Assert.Equal(["apple new node-a", "pear new node-a"], Texts(vm));

        to.SelectedDate = DateTime.Today.AddDays(-5);
        PressApply(window);
        Assert.True(error.IsEffectivelyVisible);
        Assert.Equal("The From date is after the To date. Choose the dates again.", error.Text);
        Assert.Equal(["apple new node-a", "pear new node-a"], Texts(vm));

        from.SelectedDate = DateTime.Today.AddDays(-5);
        Pump();
        Assert.False(error.IsVisible, "the message is about the dates before");
        PressApply(window);
        Assert.Equal(["apple old node-a", "pear old node-a"], Texts(vm));

        // The same day on both sides is one whole day, not an error.
        Assert.False(vm.HasRangeError);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Each_conversation_keeps_its_own_filter()
    {
        var vm = CreateWithFourKinds();
        var window = Show(vm);
        await SearchAsync(vm, "apple");
        await ChooseDayAsync(vm, 5);

        vm.SelectedPeer = Peer(vm, "node-b");
        Assert.Equal(4, Texts(vm).Length);
        Assert.Equal("", vm.FilterMark);
        Assert.Equal("", vm.SearchText);
        await SearchAsync(vm, "pear");
        Assert.Equal(["pear old node-b", "pear new node-b"], Texts(vm));

        vm.SelectedPeer = Peer(vm, "node-a");
        Assert.Equal(["apple old node-a"], Texts(vm));
        Assert.Equal("Search and date filter active", vm.FilterMark);
        // The boxes show what is on.
        Assert.Equal("apple", vm.SearchText);
        Assert.Equal(DateTime.Today.AddDays(-5),
            window.FindControl<CalendarDatePicker>("RangeFromPicker")!.SelectedDate);

        await vm.ShowAllCommand.ExecuteAsync(null);
        vm.SelectedPeer = Peer(vm, "node-b");
        Pump();
        Assert.Equal("Search active", vm.FilterMark);
        window.Close();
    }

    [AvaloniaFact]
    public async Task With_all_ticked_the_filter_counts_for_every_conversation()
    {
        var vm = CreateWithFourKinds();
        vm.SearchAllConversations = true;
        await SearchAsync(vm, "apple");
        Assert.Equal(4, Texts(vm).Length);

        vm.SelectedPeer = Peer(vm, "node-b");
        Assert.Equal(["apple old node-b", "apple new node-b"], Texts(vm));
        await ChooseDayAsync(vm, 5);
        vm.SelectedPeer = Peer(vm, "node-a");
        Assert.Equal(["apple old node-a"], Texts(vm));
        Assert.True(vm.SearchAllConversations);

        // Without the tick it goes on here only.
        vm.SearchAllConversations = false;
        Assert.Equal(["apple old node-a"], Texts(vm));
        vm.SelectedPeer = Peer(vm, "node-b");
        Assert.Equal(4, Texts(vm).Length);
        Assert.Equal("", vm.FilterMark);
    }

    [AvaloniaFact]
    public async Task A_new_message_that_does_not_match_is_announced_and_show_all_shows_it()
    {
        var vm = CreateWithFourKinds();
        var window = Show(vm);
        vm.SetWindowActive(true);
        var bar = window.FindControl<Control>("HiddenNewBar")!;
        await SearchAsync(vm, "apple");

        _chat.Deliver(Message("node-a", "an APPLE that matches", 0));
        _chat.Deliver(Message("node-b", "pear for the other conversation", 0));
        Pump();
        Assert.Contains("an APPLE that matches", Texts(vm));
        Assert.False(bar.IsVisible);

        _chat.Deliver(Message("node-a", "pear from Alice", 0));
        vm.ComposeText = "pear from me";
        await vm.SendCommand.ExecuteAsync(null);
        Pump();
        Assert.DoesNotContain("pear from me", Texts(vm));
        Assert.True(bar.IsVisible);
        Assert.Equal("2 new messages are hidden by the filter.", vm.HiddenNewText);

        await vm.ShowAllCommand.ExecuteAsync(null);
        Assert.Contains("pear from me", Texts(vm));
        Assert.Contains("pear from Alice", Texts(vm));
        Assert.False(bar.IsVisible);
        Assert.Equal("", vm.FilterMark);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_notice_is_there_again_after_a_visit_to_another_peer()
    {
        var vm = CreateWithFourKinds();
        vm.SetWindowActive(true);
        await SearchAsync(vm, "apple");
        vm.ComposeText = "pear from me";
        await vm.SendCommand.ExecuteAsync(null);
        Pump();
        Assert.Equal(1, vm.HiddenNew);

        vm.SelectedPeer = Peer(vm, "node-b");
        Pump();
        Assert.False(vm.HasHiddenNew, "it is about the other conversation");

        // What arrives in the meantime is hidden there too.
        _chat.Deliver(Message("node-a", "pear while away", 0));
        _chat.Deliver(Message("node-a", "apple while away", 0));
        Pump();
        Assert.False(vm.HasHiddenNew);

        vm.SelectedPeer = Peer(vm, "node-a");
        Assert.Contains("apple while away", Texts(vm));
        Assert.Equal(2, vm.HiddenNew);

        // Another search counts only what it hides itself.
        await SearchAsync(vm, "while away");
        Pump();
        Assert.Equal(1, vm.HiddenNew);

        await vm.ShowAllCommand.ExecuteAsync(null);
        Assert.Contains("pear from me", Texts(vm));
        Assert.False(vm.HasHiddenNew);
        vm.SelectedPeer = Peer(vm, "node-b");
        vm.SelectedPeer = Peer(vm, "node-a");
        Pump();
        Assert.False(vm.HasHiddenNew);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Open_shows_the_message_also_in_the_conversation_that_is_already_open(bool search)
    {
        for (var i = 0; i < 60; i++)
            AddMessage("node-a", $"pear {i}", 0);
        var vm = CreateWithFourKinds();
        var window = Show(vm);
        if (search)
            await SearchAsync(vm, "apple");
        else
            await ChooseDayAsync(vm, 5);
        vm.SetWindowActive(false);
        _chat.Deliver(Message("node-a", "pear just now", 0));
        Pump();

        vm.NewMessages.Rows.Single().OpenCommand.Execute(null);
        window.ShowNewestMessage();
        Pump();

        Assert.Equal("pear just now", Texts(vm)[^1]);
        Assert.Contains(window.FindControl<ListBox>("MessageList")!.GetRealizedContainers(),
            c => c.DataContext is MessageViewModel { Text: "pear just now" });
        Assert.False(vm.HasHiddenNew);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Text_that_is_only_typed_does_not_filter_and_an_empty_search_ends_it()
    {
        var vm = CreateWithFourKinds();
        vm.SearchText = "apple";
        Assert.Equal("", vm.FilterMark);
        await SearchAsync(vm, "nothing like this");
        Assert.Empty(Texts(vm));
        Assert.Equal("No messages match the filter.", vm.EmptyConversationText);

        await SearchAsync(vm, " ");

        Assert.Equal(4, Texts(vm).Length);
        Assert.Equal("", vm.FilterMark);
    }

    [AvaloniaFact]
    public async Task Hits_inside_the_dates_are_found_behind_many_newer_ones()
    {
        for (var i = 0; i < 250; i++)
            AddMessage("node-a", "apple", 0);
        var vm = CreateWithFourKinds();
        await SearchAsync(vm, "apple");
        await ChooseDayAsync(vm, 5);

        Assert.Equal(["apple old node-a"], Texts(vm));
    }

    [AvaloniaFact]
    public async Task A_slow_search_does_not_replace_the_view_chosen_after_it()
    {
        var vm = CreateWithFourKinds();
        var disk = new TaskCompletionSource();
        _chat.SearchGate = disk.Task;
        vm.SearchText = "apple";
        var search = vm.SearchCommand.ExecuteAsync(null);
        await vm.ClearSearchCommand.ExecuteAsync(null);
        disk.SetResult();
        await search;

        Assert.Equal(4, Texts(vm).Length);
    }

    [AvaloniaFact]
    public async Task Hidden_messages_get_no_read_receipt_until_the_filter_is_cleared()
    {
        var vm = CreateWithFourKinds();
        vm.SetWindowActive(true);
        vm.SelectedPeer = Peer(vm, "node-b");
        await SearchAsync(vm, "apple");
        vm.SelectedPeer = Peer(vm, "node-a");
        _chat.Deliver(Message("node-b", "pear just now", 0));
        Pump();
        _chat.MarkedRead.Clear();

        vm.SelectedPeer = Peer(vm, "node-b");
        Pump();
        Assert.Empty(_chat.MarkedRead);
        Assert.Equal(1, Peer(vm, "node-b").Unread);

        await vm.ClearSearchCommand.ExecuteAsync(null);
        Pump();
        Assert.Contains("node-b", _chat.MarkedRead);
        Assert.Equal(0, Peer(vm, "node-b").Unread);
    }

    [AvaloniaFact]
    public async Task Open_in_the_popup_clears_the_filters_that_would_hide_the_message()
    {
        var vm = CreateWithFourKinds();
        var window = Show(vm);
        window.FindControl<CalendarDatePicker>("RangeFromPicker")!.SelectedDate = DateTime.Today.AddDays(-5);
        window.FindControl<CalendarDatePicker>("RangeToPicker")!.SelectedDate = DateTime.Today.AddDays(-5);
        Pump();
        Assert.Equal("", vm.FilterMark);
        PressApply(window);
        Assert.Equal("Date filter active", vm.FilterMark);
        vm.SearchAllConversations = true;
        await SearchAsync(vm, "apple");
        _chat.Deliver(Message("node-b", "pear just now", 0));
        Pump();

        vm.OpenConversation("node-b");

        Assert.Contains("pear just now", Texts(vm));
        Assert.Equal("", vm.FilterMark);
        Assert.Null(window.FindControl<CalendarDatePicker>("RangeFromPicker")!.SelectedDate);
        Assert.Null(window.FindControl<CalendarDatePicker>("RangeToPicker")!.SelectedDate);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Clearing_the_dates_without_a_peer_ends_the_filter_too()
    {
        var vm = Create();
        vm.RangeFrom = vm.RangeTo = DateTimeOffset.Now;
        await vm.ApplyRangeCommand.ExecuteAsync(null);
        vm.SelectedPeer = null;

        await vm.ClearRangeCommand.ExecuteAsync(null);

        Assert.False(vm.HasActiveRange);
    }

    [AvaloniaFact]
    public async Task A_long_name_and_the_mark_fit_beside_the_arrow_in_the_narrowest_window()
    {
        var vm = Create("A very long display name that a peer has chosen to see what happens with it");
        vm.ToggleSearchPanelCommand.Execute(null);
        vm.RangeFrom = vm.RangeTo = DateTimeOffset.Now;
        await vm.ApplyRangeCommand.ExecuteAsync(null);
        vm.SearchText = "hello";
        await vm.SearchCommand.ExecuteAsync(null);
        var window = Show(vm, 820);

        var title = BoundsIn(window, "ConversationTitleText");
        var dot = BoundsIn(window, "ConversationStatusDot");
        var arrow = BoundsIn(window, "SearchPanelButton");
        Assert.True(window.FindControl<TextBlock>("FilterMark")!.IsEffectivelyVisible);
        Assert.True(title.Width > 100, $"title {title}");
        Assert.True(title.Right <= dot.Left && dot.Right <= arrow.Left, $"title {title}, dot {dot}, arrow {arrow}");
        Assert.True(arrow.Right <= window.ClientSize.Width, $"arrow {arrow}");
        window.Close();
    }

    [AvaloniaFact]
    public void The_newest_message_stays_in_view_when_the_panel_opens()
    {
        for (var i = 0; i < 60; i++)
            _chat.AddHistory(new ChatMessage
            {
                Id = Guid.NewGuid(), LocalNodeId = "self", PeerNodeId = "node-a", PeerName = "Alice",
                Text = $"message {i}",
                IsIncoming = true, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(i - 60)
            });
        _chat.Settings.ShowSearchPanel = false;
        var vm = Create();
        var window = Show(vm);
        // As in the app: the conversation is loaded into a window that is already there.
        vm.SelectedPeer = Peer(vm, "node-b");
        Pump();
        vm.SelectedPeer = Peer(vm, "node-a");
        Pump();
        var scroll = window.FindControl<ListBox>("MessageList")!.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height, "the conversation should need scrolling");
        Assert.True(FromEnd() < 1, $"not at the end before: {FromEnd()}");

        vm.ToggleSearchPanelCommand.Execute(null);
        Pump();
        Assert.True(FromEnd() < 1, $"the newest message moved out of view by {FromEnd()}");

        // Someone who reads older messages keeps the place.
        scroll.Offset = new Vector(0, 300);
        Pump();
        vm.ToggleSearchPanelCommand.Execute(null);
        vm.ToggleSearchPanelCommand.Execute(null);
        Pump();
        Assert.Equal(300, scroll.Offset.Y, 1.0);
        window.Close();

        double FromEnd() => scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y;
    }
}

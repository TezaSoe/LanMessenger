using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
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
        Assert.True(panel.IsVisible, "open by default");
        Assert.All(new[] { "SearchBox", "RangeFromPicker", "RangeToPicker" },
            name => Assert.Contains(panel, window.FindControl<Control>(name)!.GetVisualAncestors()));
        var listHeight = window.FindControl<ListBox>("MessageList")!.Bounds.Height;

        window.FindControl<Button>("SearchPanelButton")!.Command!.Execute(null);
        _chat.RaiseTyping("node-a", true);
        Pump();

        Assert.False(panel.IsVisible);
        Assert.Equal("▸", vm.SearchPanelGlyph);
        Assert.True(window.FindControl<TextBlock>("ConversationTitleText")!.IsEffectivelyVisible);
        Assert.True(window.FindControl<TextBlock>("TypingLine")!.IsEffectivelyVisible);
        Assert.True(window.FindControl<ListBox>("MessageList")!.Bounds.Height > listHeight + 60,
            "the conversation should get the room");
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
    public async Task An_older_settings_file_starts_with_the_panel_open_and_the_choice_is_saved()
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
            Assert.True(settings.ShowSearchPanel);

            settings.ShowSearchPanel = false;
            // The Settings window saves a clone, which must keep the choice.
            await store.SaveAsync(settings.Clone(), ct);

            Assert.False((await store.LoadAsync(ct)).ShowSearchPanel);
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
    public async Task Both_filters_stay_on_for_another_peer_and_back()
    {
        var vm = CreateWithFourKinds();
        await SearchAsync(vm, "apple");
        vm.SelectedPeer = Peer(vm, "node-b");
        Assert.Equal(["apple old node-b", "apple new node-b"], Texts(vm));
        Assert.Equal("Search active", vm.FilterMark);

        await ChooseDayAsync(vm, 5);
        vm.SelectedPeer = Peer(vm, "node-a");
        Assert.Equal(["apple old node-a"], Texts(vm));
        Assert.Equal("Search and date filter active", vm.FilterMark);
    }

    [AvaloniaFact]
    public async Task A_search_in_all_conversations_goes_on_in_the_peer_that_is_opened()
    {
        var vm = CreateWithFourKinds();
        vm.SearchAllConversations = true;
        await SearchAsync(vm, "apple");
        Assert.Equal(4, Texts(vm).Length);

        vm.SelectedPeer = Peer(vm, "node-b");

        Assert.Equal(["apple old node-b", "apple new node-b"], Texts(vm));
        Assert.False(vm.SearchAllConversations);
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
        await SearchAsync(vm, "apple");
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

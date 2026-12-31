using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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

        // Another conversation is loaded in full, within the dates: the search is over.
        vm.SelectedPeer = Peer(vm, "node-b");
        Pump();
        Assert.Equal("Date filter active", vm.FilterMark);

        await vm.ClearRangeCommand.ExecuteAsync(null);
        Pump();
        Assert.False(vm.ShowFilterMark);

        await vm.SearchCommand.ExecuteAsync(null);
        Pump();
        Assert.Equal("Search active", vm.FilterMark);
        vm.ClearSearchCommand.Execute(null);
        Pump();
        Assert.False(vm.ShowFilterMark);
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

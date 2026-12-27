using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using Xunit;

namespace LanMessenger.App.Tests;

public sealed class OfflinePeersTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("lm-offline-");
    private readonly StubChatService _chat = new();

    public void Dispose()
    {
        try { _data.Delete(true); }
        catch (IOException) { }
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static ChatMessage Message(string nodeId, string name, string text = "hello") => new()
    {
        LocalNodeId = "self", PeerNodeId = nodeId, PeerName = name, Text = text,
        State = MessageState.Delivered, IsIncoming = true
    };

    private async Task<MainViewModel> CreateAsync(IKnownPeerStore? store = null)
    {
        if (store is null)
        {
            var json = new JsonKnownPeerStore(_data.FullName);
            await json.LoadAsync();
            store = json;
        }
        var vm = new MainViewModel(_chat, new AppSettings(), knownPeers: store);
        await vm.InitializeAsync();
        Pump();
        return vm;
    }

    /// <summary>Saved by an earlier session: one message, and the peer in the database's peer list.</summary>
    private void Saved(string nodeId, string name, string text = "hello")
    {
        _chat.AddHistory(Message(nodeId, name, text));
        _chat.HistoryPeers.Add(new HistoryPeer(nodeId, name, DateTimeOffset.UtcNow.AddDays(-3)));
    }

    private static string Rows(MainViewModel vm) => string.Join(" | ", vm.PeerRows.Select(row => row switch
    {
        PeerViewModel peer => peer.Name,
        OfflineHeaderViewModel header => header.Text,
        HiddenHeaderViewModel header => header.Text,
        _ => "?"
    }));

    [AvaloniaFact]
    public async Task Peers_from_an_earlier_session_are_listed_as_offline_below_the_online_ones()
    {
        Saved("node-b", "Bob");
        var vm = await CreateAsync();
        Assert.Equal("OFFLINE | Bob", Rows(vm));
        Assert.Empty(vm.Peers);

        _chat.Join("node-z", "Zoe");
        Pump();

        Assert.Equal("Zoe | OFFLINE | Bob", Rows(vm));
        Assert.Contains($"last seen {DateTime.Now.AddDays(-3):yyyy-MM-dd}", vm.OfflinePeers.Single().Detail);
    }

    [AvaloniaFact]
    public async Task An_offline_conversation_can_be_read_and_searched_but_not_written()
    {
        Saved("node-b", "Bob", "the old plan");
        var vm = await CreateAsync();

        vm.SelectedRow = vm.OfflinePeers.Single();
        Pump();

        Assert.Equal("the old plan", Assert.Single(vm.Messages).Text);
        Assert.False(vm.CanCompose);
        Assert.Equal("Bob is offline", vm.ComposeHint);
        Assert.Equal("To: (Bob is offline)", vm.ToLine);
        Assert.False(vm.ShowConversationStatus);
        vm.ComposeText = "hi";
        Assert.False(vm.SendCommand.CanExecute(null));
        vm.StagePaths([_data.FullName]);
        Assert.Empty(vm.PendingAttachments);
    }

    [AvaloniaFact]
    public async Task A_peer_that_leaves_and_returns_keeps_its_conversation_open()
    {
        var vm = await CreateAsync();
        _chat.Join("node-a", "Alice");
        Pump();
        vm.SelectedPeer = vm.Peers.Single();
        vm.SetWindowActive(true);
        _chat.Deliver(Message("node-a", "Alice"));
        Pump();
        var shown = Assert.Single(vm.Messages);

        _chat.Leave("node-a");
        Pump();

        Assert.Equal("OFFLINE | Alice", Rows(vm));
        Assert.Equal("node-a", vm.SelectedPeer?.NodeId);
        Assert.Same(shown, Assert.Single(vm.Messages));
        Assert.False(vm.CanCompose);

        _chat.MarkedRead.Clear();
        _chat.Join("node-a", "Alice");
        Pump();

        Assert.Equal("Alice", Rows(vm));
        Assert.Same(shown, Assert.Single(vm.Messages));
        Assert.True(vm.CanCompose);
        Assert.Equal(["node-a"], _chat.MarkedRead);
    }

    [AvaloniaFact]
    public async Task A_peer_without_messages_leaves_the_list()
    {
        var vm = await CreateAsync();
        _chat.Join("node-a", "Alice");
        Pump();
        vm.SelectedPeer = vm.Peers.Single();

        _chat.Leave("node-a");
        Pump();

        Assert.Empty(vm.PeerRows);
        Assert.Null(vm.SelectedPeer);
        Assert.True(vm.ShowSearching);
    }

    [AvaloniaFact]
    public async Task A_message_for_a_ticked_peer_that_left_does_not_go_to_the_open_conversation()
    {
        Saved("node-a", "Alice");
        var vm = await CreateAsync();
        _chat.Join("node-a", "Alice");
        _chat.Join("node-b", "Bob");
        _chat.Join("node-c", "Carol");
        Pump();
        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == "node-b");
        vm.ToggleRecipientCommand.Execute(vm.Peers.Single(p => p.NodeId == "node-a"));
        vm.ComposeText = "for Alice only";

        _chat.Leave("node-a");
        Pump();

        Assert.Equal("To: (Alice is offline)", vm.ToLine);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.True(vm.OfflinePeers.Single().CanTick, "the tick can still be removed");

        vm.ToggleRecipientCommand.Execute(vm.Peers.Single(p => p.NodeId == "node-c"));
        Assert.Equal("To: Carol (Alice is offline)", vm.ToLine);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(["node-c"], _chat.SentTo);
    }

    [AvaloniaFact]
    public async Task A_removed_peer_is_hidden_until_it_is_shown_again_also_after_a_restart()
    {
        Saved("node-b", "Bob");
        Saved("node-c", "Carol");
        var vm = await CreateAsync();
        var bob = vm.OfflinePeers.Single(p => p.NodeId == "node-b");
        vm.SelectedPeer = bob;

        await vm.RemoveFromListAsync(bob);
        Pump();
        Assert.Equal("OFFLINE | Carol | Hidden (1) ▸", Rows(vm));
        Assert.Null(vm.SelectedPeer);

        vm = await CreateAsync();
        Assert.Equal("OFFLINE | Carol | Hidden (1) ▸", Rows(vm));
        vm.HiddenHeader.ToggleCommand.Execute(null);
        Assert.Equal("OFFLINE | Carol | Hidden (1) ▾ | Bob", Rows(vm));

        vm.SelectedRow = vm.HiddenPeers.Single();
        Pump();
        Assert.Single(vm.Messages);

        await vm.ShowInListAsync(vm.HiddenPeers.Single());
        Pump();
        Assert.Equal("OFFLINE | Bob | Carol", Rows(vm));
        Assert.Equal("node-b", vm.SelectedPeer?.NodeId);
    }

    [AvaloniaFact]
    public async Task A_removed_peer_returns_for_good_when_it_comes_online()
    {
        Saved("node-b", "Bob");
        var vm = await CreateAsync();
        await vm.RemoveFromListAsync(vm.OfflinePeers.Single());

        _chat.Join("node-b", "Bob");
        Pump();
        Assert.Equal("Bob", Rows(vm));

        _chat.Leave("node-b");
        Pump();
        Assert.Equal("OFFLINE | Bob", Rows(vm));
    }

    [AvaloniaFact]
    public async Task An_online_peer_cannot_be_removed()
    {
        var vm = await CreateAsync();
        _chat.Join("node-a", "Alice");
        Pump();
        var alice = vm.Peers.Single();
        Assert.False(alice.CanRemoveFromList);

        await vm.RemoveFromListAsync(alice);

        Assert.Equal("Alice", Rows(vm));
    }

    [AvaloniaFact]
    public async Task A_renamed_peer_has_its_new_name_everywhere_and_the_old_one_in_the_title()
    {
        Saved("node-b", "Bob");
        var nicknames = new JsonNicknameStore(_data.FullName);
        var store = new JsonKnownPeerStore(_data.FullName);
        var vm = new MainViewModel(_chat, new AppSettings(), nicknames: nicknames, knownPeers: store);
        await vm.InitializeAsync();
        vm.SelectedPeer = vm.OfflinePeers.Single();
        Pump();
        Assert.Equal("Bob", vm.ConversationTitle);

        _chat.Join("node-b", "Robert");
        Pump();

        Assert.Equal("Robert (was Bob)", vm.ConversationTitle);
        Assert.Equal("Robert", Assert.Single(vm.Messages).Sender);
        Assert.Equal("To: Robert", vm.ToLine);

        await vm.SetNicknameAsync("node-b", "Boss");
        Pump();
        Assert.Equal("Boss", vm.ConversationTitle);
    }

    [AvaloniaFact]
    public async Task Two_node_ids_with_one_name_stay_two_entries()
    {
        Saved("node-old", "Bob");
        var vm = await CreateAsync();
        _chat.Join("node-new", "Bob", "NEWPC");
        Pump();
        Assert.Equal("Bob | OFFLINE | Bob", Rows(vm));
    }

    [AvaloniaFact]
    public async Task The_list_keeps_the_selection_while_rows_move_and_captions_cannot_be_selected()
    {
        Saved("node-a", "Alice");
        Saved("node-b", "Bob");
        var vm = await CreateAsync();
        var window = new MainWindow(dataFolder: _data.FullName) { Width = 1000, Height = 700, DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        _chat.Join("node-b", "Bob");
        Pump();
        var list = window.FindControl<ListBox>("PeerList")!;
        var box = window.FindControl<TextBox>("ComposeBox")!;
        var bob = vm.Peers.Single();
        list.SelectedItem = bob;
        Pump();
        Assert.Same(bob, vm.SelectedPeer);
        Assert.True(box.IsEffectivelyEnabled);
        var shown = Assert.Single(vm.Messages);

        _chat.Leave("node-b");
        Pump();
        Assert.Same(bob, vm.SelectedPeer);
        Assert.Same(bob, list.SelectedItem);
        Assert.Same(shown, Assert.Single(vm.Messages));
        Assert.False(box.IsEffectivelyEnabled);
        Assert.Equal("Bob is offline", box.PlaceholderText);

        _chat.Join("node-b", "Bob");
        Pump();
        Assert.Same(bob, list.SelectedItem);
        Assert.Same(shown, Assert.Single(vm.Messages));

        list.SelectedItem = vm.PeerRows.OfType<OfflineHeaderViewModel>().Single();
        Pump();
        Assert.Same(bob, vm.SelectedPeer);
        Assert.Same(bob, list.SelectedItem);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_hidden_caption_opens_the_removed_peers()
    {
        Saved("node-b", "Bob");
        var vm = await CreateAsync();
        await vm.RemoveFromListAsync(vm.OfflinePeers.Single());
        var window = new MainWindow(dataFolder: _data.FullName) { Width = 1000, Height = 700, DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        Pump();
        var caption = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Hidden (1) ▸");

        caption.Command!.Execute(null);
        Pump();

        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Bob" && t.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_pointer_and_the_arrow_keys_reach_the_offline_peers()
    {
        Saved("node-b", "Bob");
        Saved("node-c", "Carol");
        var vm = await CreateAsync();
        await vm.RemoveFromListAsync(vm.OfflinePeers.Single(p => p.NodeId == "node-c"));
        var window = new MainWindow(dataFolder: _data.FullName) { Width = 1000, Height = 700, DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        _chat.Join("node-a", "Alice");
        Pump();
        var list = window.FindControl<ListBox>("PeerList")!;

        void Click(object row, double x)
        {
            var container = list.ContainerFromItem(row)!;
            var point = container.TranslatePoint(new Point(x, container.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump();
        }

        Click(vm.Peers.Single(), 100);
        Assert.Equal("node-a", vm.SelectedPeer?.NodeId);

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Pump();
        Assert.Equal("node-b", vm.SelectedPeer?.NodeId);

        Click(vm.PeerRows.OfType<OfflineHeaderViewModel>().Single(), 30);
        Assert.Equal("node-b", vm.SelectedPeer?.NodeId);

        Click(vm.HiddenHeader, 40);
        Assert.True(vm.HiddenHeader.IsExpanded);
        Assert.Equal("node-b", vm.SelectedPeer?.NodeId);

        Click(vm.HiddenPeers.Single(), 100);
        Assert.Equal("node-c", vm.SelectedPeer?.NodeId);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Remove_from_list_asks_first()
    {
        var owner = new Window();
        owner.Show();
        var answer = ConfirmWindow.AskAsync(owner, "Remove from list", "Remove Bob from the list?", "Explanation", "Remove");
        Pump();
        var dialog = Assert.IsType<ConfirmWindow>(Assert.Single(owner.OwnedWindows));
        var button = dialog.FindControl<Button>("ConfirmButton")!;
        Assert.Equal("Remove", button.Content);

        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.True(await answer);

        answer = ConfirmWindow.AskAsync(owner, "Remove from list", "Remove Bob from the list?", "Explanation", "Remove");
        Pump();
        owner.OwnedWindows.Single().Close();
        Pump();
        Assert.False(await answer);
        owner.Close();
    }
}

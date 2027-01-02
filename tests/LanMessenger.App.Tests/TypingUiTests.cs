using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LanMessenger.App.ViewModels;
using LanMessenger.App.Views;
using LanMessenger.Core;
using LanMessenger.Core.Models;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LanMessenger.App.Tests;

public class TypingUiTests
{
    private readonly StubChatService _chat = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    /// <summary>Alice and Bob are online and Alice's conversation is open.</summary>
    private MainViewModel Create()
    {
        var vm = new MainViewModel(_chat, new AppSettings { ShowSearchPanel = true }, clock: _clock);
        _chat.Join("node-a", "Alice");
        _chat.Join("node-b", "Bob");
        Pump();
        vm.SelectedPeer = Peer(vm, "node-a");
        Pump();
        return vm;
    }

    private static PeerViewModel Peer(MainViewModel vm, string id) => vm.Peers.Single(p => p.NodeId == id);

    [AvaloniaFact]
    public void Writing_is_announced_at_once_and_then_at_most_every_three_seconds()
    {
        var vm = Create();
        vm.ComposeText = "h";
        vm.ComposeText = "he";
        _clock.Advance(TimeSpan.FromSeconds(2));
        vm.ComposeText = "hel";
        Assert.Equal(["node-a:on"], _chat.TypingSent);

        _clock.Advance(TimeSpan.FromSeconds(1));
        vm.ComposeText = "hell";
        Assert.Equal(["node-a:on", "node-a:on"], _chat.TypingSent);
    }

    [AvaloniaFact]
    public void Focus_and_selecting_text_say_nothing()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.AttachViewModel(vm);
        window.Show();
        var box = window.FindControl<TextBox>("ComposeBox")!;
        box.Text = "draft";
        Pump();
        Assert.Equal(["node-a:on"], _chat.TypingSent);
        _clock.Advance(TimeSpan.FromMinutes(1));

        window.FindControl<TextBox>("SearchBox")!.Focus();
        box.Focus();
        box.SelectAll();
        Pump();

        Assert.Equal(["node-a:on"], _chat.TypingSent);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Emptying_the_box_and_sending_end_it()
    {
        var vm = Create();
        vm.ComposeText = "h";
        vm.ComposeText = "";
        Assert.Equal(["node-a:on", "node-a:off"], _chat.TypingSent);

        vm.ComposeText = "hello";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(["node-a:on", "node-a:off", "node-a:on", "node-a:off"], _chat.TypingSent);
    }

    [AvaloniaFact]
    public void Another_conversation_or_a_second_recipient_ends_it()
    {
        var vm = Create();
        vm.ComposeText = "h";
        vm.SelectedPeer = Peer(vm, "node-b");
        Assert.Equal(["node-a:on", "node-a:off"], _chat.TypingSent);

        vm.ComposeText = "he";
        Assert.Equal("node-b:on", _chat.TypingSent[^1]);
        vm.ToggleRecipientCommand.Execute(Peer(vm, "node-a"));
        vm.ToggleRecipientCommand.Execute(Peer(vm, "node-b"));
        var before = _chat.TypingSent.ToList();
        Assert.Equal("node-b:off", before[^1]);

        _clock.Advance(TimeSpan.FromMinutes(1));
        vm.ComposeText = "hel";
        Assert.Equal(before, _chat.TypingSent);
    }

    [AvaloniaFact]
    public void Nothing_is_sent_when_the_setting_is_off()
    {
        var vm = Create();
        _chat.Settings.ShowTyping = false;
        vm.ComposeText = "h";
        Assert.Empty(_chat.TypingSent);
    }

    [AvaloniaFact]
    public void The_line_shows_for_the_open_conversation_and_ends_by_itself()
    {
        var vm = Create();
        _chat.RaiseTyping("node-a", true);
        Pump();
        Assert.Equal("Alice is typing…", vm.TypingText);

        _clock.Advance(TimeSpan.FromSeconds(4));
        _chat.RaiseTyping("node-a", true);
        _clock.Advance(TimeSpan.FromSeconds(4));
        Pump();
        Assert.True(vm.ShowTyping, "a repeated notice keeps the line");

        _clock.Advance(TimeSpan.FromSeconds(1));
        Pump();
        Assert.False(vm.ShowTyping);
        Assert.Equal("", vm.TypingText);
    }

    [AvaloniaFact]
    public void The_message_a_stop_and_going_offline_end_the_line()
    {
        var vm = Create();
        _chat.RaiseTyping("node-a", true);
        _chat.Deliver(new ChatMessage
        {
            LocalNodeId = "self", PeerNodeId = "node-a", PeerName = "Alice", Text = "hi",
            State = MessageState.Delivered, IsIncoming = true
        });
        Pump();
        Assert.False(vm.ShowTyping);

        _chat.RaiseTyping("node-a", true);
        _chat.RaiseTyping("node-a", false);
        Assert.False(vm.ShowTyping);

        _chat.RaiseTyping("node-a", true);
        Assert.True(vm.ShowTyping);
        _chat.Leave("node-a");
        Pump();
        Assert.False(vm.ShowTyping);
        _chat.RaiseTyping("node-a", true);
        _chat.RaiseTyping("nobody", true);
        Assert.False(vm.ShowTyping);
    }

    [AvaloniaFact]
    public void A_peer_of_another_conversation_is_marked_only_in_the_list()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.AttachViewModel(vm);
        window.Show();
        Pump();
        int Marks() => window.GetVisualDescendants().OfType<TextBlock>()
            .Count(t => t.Classes.Contains("peerTyping") && t.IsEffectivelyVisible);
        var line = window.FindControl<TextBlock>("TypingLine")!;
        var hint = window.FindControl<TextBlock>("DropHint")!;
        var list = window.FindControl<ListBox>("MessageList")!;
        var top = list.Bounds.Height;
        Assert.Equal(0, Marks());

        _chat.RaiseTyping("node-b", true);
        Pump();
        Assert.Equal(1, Marks());
        Assert.False(line.IsVisible);

        _chat.RaiseTyping("node-a", true);
        Pump();
        Assert.True(line.IsVisible);
        Assert.False(hint.IsVisible);
        Assert.Equal(top, list.Bounds.Height);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Settings_saves_the_choice()
    {
        AppSettings? saved = null;
        _chat.Saved = s => saved = s;
        var settings = new SettingsViewModel(_chat, new AppSettings());
        Assert.True(settings.ShowTyping);
        settings.ShowTyping = false;
        Assert.True(await settings.SaveAsync());
        Assert.False(saved!.ShowTyping);
    }
}

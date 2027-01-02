using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LanMessenger.App.ViewModels;
using LanMessenger.Core;
using LanMessenger.Core.Models;
using Xunit;

namespace LanMessenger.App.Tests;

public class MessageFailureTests
{
    private const string Reason = "Bob has an older LAN Messenger without encryption. Update it on that computer.";
    private readonly StubChatService _chat = new();

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static void Open(MainViewModel vm, string nodeId)
    {
        vm.SelectedPeer = vm.Peers.Single(p => p.NodeId == nodeId);
        Pump();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_reason_stays_when_another_conversation_was_open(bool failsWhileOpen)
    {
        var message = new ChatMessage
        {
            Id = Guid.NewGuid(), LocalNodeId = "self", PeerNodeId = "node-b", PeerName = "Bob", Text = "hello",
            TimestampUtc = DateTimeOffset.UtcNow, State = MessageState.Pending
        };
        _chat.AddHistory(message);
        var vm = new MainViewModel(_chat, new AppSettings());
        _chat.Join("node-a", "Alice");
        _chat.Join("node-b", "Bob");
        Pump();
        Open(vm, failsWhileOpen ? "node-b" : "node-a");
        _chat.ChangeState(message, MessageState.Failed, Reason);
        Pump();

        Open(vm, "node-a");
        Open(vm, "node-b");
        Assert.Equal(Reason, Assert.Single(vm.Messages).Failure);

        // Delivered after the update of the other computer: the old reason must not come back.
        _chat.ChangeState(message, MessageState.Delivered);
        Pump();
        Assert.False(Assert.Single(vm.Messages).HasFailure);
        Open(vm, "node-a");
        Open(vm, "node-b");
        Assert.False(Assert.Single(vm.Messages).HasFailure);
    }
}

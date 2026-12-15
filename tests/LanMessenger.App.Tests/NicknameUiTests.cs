using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LanMessenger.App.ViewModels;
using LanMessenger.Core;
using LanMessenger.Core.Hubs;
using LanMessenger.Core.Models;
using LanMessenger.Core.Storage;
using Xunit;

namespace LanMessenger.App.Tests;

public class NicknameUiTests
{
    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lanmessenger-nickname-ui",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task<(JsonNicknameStore Store, MainViewModel ViewModel, TempDir Temp)> CreateAsync()
    {
        var temp = new TempDir();
        var store = new JsonNicknameStore(temp.Path);
        await store.LoadAsync();
        var viewModel = new MainViewModel(new StubChatService(), new AppSettings(), nicknames: store);
        return (store, viewModel, temp);
    }

    [AvaloniaFact]
    public async Task A_nickname_is_shown_in_the_peer_list_and_the_to_line()
    {
        var (_, viewModel, temp) = await CreateAsync();
        using var _ = temp;
        var chat = (StubChatService)viewModel.Chat;
        chat.Join("node-1", "Alice");
        Dispatcher.UIThread.RunJobs();

        var peer = Assert.Single(viewModel.Peers);
        viewModel.ToggleRecipientCommand.Execute(peer);
        await viewModel.SetNicknameAsync("node-1", "  Boss  ");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Boss", peer.Nickname);
        Assert.Equal("Boss", peer.Name);
        Assert.Equal("Alice", peer.RealName);
        Assert.Contains("Alice", peer.Detail);
        Assert.Contains("Boss", viewModel.ToLine);
        Assert.DoesNotContain("Alice", viewModel.ToLine);

        await viewModel.SetNicknameAsync("node-1", "   ");
        Dispatcher.UIThread.RunJobs();

        Assert.Null(peer.Nickname);
        Assert.Equal("Alice", peer.Name);
        Assert.DoesNotContain("Alice", peer.Detail);
    }

    [AvaloniaFact]
    public async Task Two_peers_with_the_same_real_name_show_their_own_nicknames()
    {
        var (_, viewModel, temp) = await CreateAsync();
        using var _ = temp;
        var chat = (StubChatService)viewModel.Chat;
        chat.Join("node-a", "Alice", host: "desk-a");
        chat.Join("node-b", "Alice", host: "desk-b");
        Dispatcher.UIThread.RunJobs();

        await viewModel.SetNicknameAsync("node-a", "Left desk");
        await viewModel.SetNicknameAsync("node-b", "Right desk");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Left desk", "Right desk"], viewModel.Peers.Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.All(viewModel.Peers, peer => Assert.Equal("Alice", peer.RealName));
    }

    [AvaloniaFact]
    public async Task A_peer_renaming_itself_keeps_the_nickname_and_updates_the_real_name_line()
    {
        var (_, viewModel, temp) = await CreateAsync();
        using var _ = temp;
        var chat = (StubChatService)viewModel.Chat;
        chat.Join("node-1", "Alice");
        Dispatcher.UIThread.RunJobs();
        var peer = Assert.Single(viewModel.Peers);
        await viewModel.SetNicknameAsync("node-1", "Boss");
        Dispatcher.UIThread.RunJobs();

        chat.Join("node-1", "Alice Smith");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Boss", peer.Name);
        Assert.Equal("Alice Smith", peer.RealName);
        Assert.Contains("Alice Smith", peer.Detail);
    }

    [AvaloniaFact]
    public async Task Peers_sort_by_the_nickname_not_the_real_name()
    {
        var (_, viewModel, temp) = await CreateAsync();
        using var _ = temp;
        var chat = (StubChatService)viewModel.Chat;
        chat.Join("node-z", "Zoe");
        chat.Join("node-b", "Bob");
        Dispatcher.UIThread.RunJobs();

        await viewModel.SetNicknameAsync("node-z", "Aaron");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Aaron", "Bob"], viewModel.Peers.Select(p => p.Name));
        Assert.Equal("Zoe", viewModel.Peers[0].RealName);
    }

    [AvaloniaFact]
    public async Task The_popup_and_a_message_sender_use_the_nickname()
    {
        var (store, viewModel, temp) = await CreateAsync();
        using var _ = temp;
        var chat = (StubChatService)viewModel.Chat;
        chat.Join("node-1", "Alice");
        Dispatcher.UIThread.RunJobs();
        chat.Deliver(new ChatMessage
        {
            LocalNodeId = "self",
            PeerNodeId = "node-1",
            PeerName = "Alice",
            Text = "Are you there?",
            IsIncoming = true
        });
        Dispatcher.UIThread.RunJobs();

        await viewModel.SetNicknameAsync("node-1", "Boss");
        Dispatcher.UIThread.RunJobs();

        var row = Assert.Single(viewModel.NewMessages.Rows);
        Assert.Equal("Boss", row.Sender);

        var message = new MessageViewModel(new ChatMessage
        {
            LocalNodeId = "self",
            PeerNodeId = "node-1",
            PeerName = "Alice",
            Text = "Are you there?",
            IsIncoming = true
        }, chat, store);
        Assert.Equal("Boss", message.Sender);
    }

    [AvaloniaFact]
    public async Task Renaming_a_peer_updates_the_transfer_cards_already_in_the_timeline()
    {
        var (_, viewModel, temp) = await CreateAsync();
        using var _ = temp;
        var chat = (StubChatService)viewModel.Chat;
        chat.Join("node-1", "Alice");
        Dispatcher.UIThread.RunJobs();
        viewModel.SelectedPeer = Assert.Single(viewModel.Peers);

        chat.OfferIncoming(new FileOfferDto
        {
            TransferId = Guid.NewGuid(),
            FromNodeId = "node-1",
            FromName = "Alice",
            Title = "invoice.pdf",
            Files = [new FileEntryDto("file-1", "invoice.pdf", 10, "", "token")],
            TotalBytes = 10,
            ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30)
        });
        Dispatcher.UIThread.RunJobs();

        var card = Assert.Single(viewModel.Transfers);
        Assert.Equal("Alice", card.Sender);
        Assert.Contains(card, viewModel.Timeline.OfType<TransferViewModel>());

        await viewModel.SetNicknameAsync("node-1", "Boss");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Boss", card.Sender);
    }

    private sealed class FailingNicknameStore : INicknameStore
    {
        public event EventHandler<string>? Changed
        {
            add { }
            remove { }
        }

        public string? GetNickname(string nodeId) => null;

        public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task SetNicknameAsync(string nodeId, string? nickname, CancellationToken ct = default) =>
            throw new IOException("nicknames.json is read-only");
    }

    [AvaloniaFact]
    public async Task A_nickname_that_cannot_be_saved_is_reported_and_does_not_crash()
    {
        var viewModel = new MainViewModel(new StubChatService(), new AppSettings(),
            nicknames: new FailingNicknameStore());
        var chat = (StubChatService)viewModel.Chat;
        chat.Join("node-1", "Alice");
        Dispatcher.UIThread.RunJobs();

        await viewModel.SetNicknameAsync("node-1", "Boss");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Could not save the nickname: nicknames.json is read-only", viewModel.StatusText);
        Assert.Equal("Alice", Assert.Single(viewModel.Peers).Name);
    }
}

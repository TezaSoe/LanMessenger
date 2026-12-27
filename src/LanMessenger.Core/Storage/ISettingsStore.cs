using System.Text.Json;
using LanMessenger.Core.Discovery;
using LanMessenger.Core.Models;

namespace LanMessenger.Core.Storage;

public interface ISettingsStore
{
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
}

public interface IMessageStore
{
    /// <summary>Stores a message, replacing one with the same id. Returns true when it was new.</summary>
    Task<bool> SaveMessageAsync(ChatMessage message, CancellationToken ct = default);
    Task UpdateMessageStateAsync(Guid messageId, MessageState state, CancellationToken ct = default);
    Task<ChatMessage?> GetMessageAsync(Guid messageId, CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessage>> GetConversationAsync(string peerNodeId, int limit = 500, CancellationToken ct = default);
    /// <summary>Older page of one conversation: rows strictly before <paramref name="beforeUnixMs"/>, oldest first.</summary>
    Task<IReadOnlyList<ChatMessage>> GetConversationPageAsync(string peerNodeId, long beforeUnixMs, int limit,
        CancellationToken ct = default) =>
        GetConversationAsync(peerNodeId, int.MaxValue, ct);
    Task<IReadOnlyList<ChatMessage>> SearchAsync(string query, string? peerNodeId, int limit,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ChatMessage>>([]);
    Task<IReadOnlyList<ChatMessage>> GetConversationRangeAsync(string peerNodeId, long fromUnixMs, long toUnixMs,
        CancellationToken ct = default) =>
        GetConversationAsync(peerNodeId, int.MaxValue, ct);
    Task<IReadOnlyList<ChatMessage>> GetRecentAsync(int limit = 200, CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessage>> GetPendingAsync(CancellationToken ct = default);
    Task DeleteMessageAsync(Guid messageId, CancellationToken ct = default);

    /// <summary>Every peer with at least one saved message.</summary>
    Task<IReadOnlyList<HistoryPeer>> GetPeersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<HistoryPeer>>([]);
}

public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonSettingsStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "settings.json");
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await ReadAsync(ct).ConfigureAwait(false);
            Migrate(settings);
            settings.SettingsVersion = AppSettings.CurrentVersion;
            return settings;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<AppSettings> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
            return new AppSettings();
        try
        {
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, ct).ConfigureAwait(false)
                   ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    /// <summary>
    /// Files written by v1.0.0 saved the ports even when they were the defaults, so a moved default would
    /// otherwise never reach an existing install. Only those exact numbers move; anything the user chose
    /// stays. The two ports are independent.
    /// </summary>
    private static void Migrate(AppSettings settings)
    {
        if (settings.SettingsVersion >= AppSettings.CurrentVersion)
            return;

        if (settings.HubPort == DefaultPorts.LegacyHub)
            settings.HubPort = DefaultPorts.Hub;
        if (settings.DiscoveryPort == DefaultPorts.LegacyDiscovery)
            settings.DiscoveryPort = DefaultPorts.Discovery;

        for (var i = 0; i < settings.ManualPeers.Count; i++)
        {
            var entry = settings.ManualPeers[i];
            if (string.IsNullOrWhiteSpace(entry) || !UdpDiscoveryService.TryParseEndpoint(entry, out var peer))
                continue;
            if (peer.Port == DefaultPorts.LegacyDiscovery)
                settings.ManualPeers[i] = $"{peer.Address}:{DefaultPorts.Discovery}";
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            settings.SettingsVersion = AppSettings.CurrentVersion;
            var temp = _path + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct).ConfigureAwait(false);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}

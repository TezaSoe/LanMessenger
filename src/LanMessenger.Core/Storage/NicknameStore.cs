using System.Text;
using System.Text.Json;

namespace LanMessenger.Core.Storage;

/// <summary>
/// Local, never-transmitted names for peers. A nickname is keyed by node id, so it follows the peer
/// even when it changes its real name.
/// </summary>
public interface INicknameStore
{
    /// <summary>Longest nickname kept, in text elements (a surrogate pair counts as one).</summary>
    const int MaxLength = 64;

    /// <summary>Raised with the node id whose nickname was set or cleared.</summary>
    event EventHandler<string>? Changed;

    string? GetNickname(string nodeId);

    Task LoadAsync(CancellationToken ct = default);

    /// <summary>Sets a trimmed nickname, or clears it when the text is empty or null.</summary>
    Task SetNicknameAsync(string nodeId, string? nickname, CancellationToken ct = default);
}

/// <summary>
/// A small nicknames.json beside settings.json. It is separate from settings so saving Settings can
/// never overwrite it, and a corrupt file starts empty instead of stopping the app.
/// </summary>
public sealed class JsonNicknameStore : INicknameStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, string> _nicknames = new(StringComparer.Ordinal);

    public JsonNicknameStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "nicknames.json");
    }

    public event EventHandler<string>? Changed;

    public string FilePath => _path;

    public string? GetNickname(string nodeId) =>
        _nicknames.TryGetValue(nodeId, out var nickname) && nickname.Length > 0 ? nickname : null;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _nicknames = await ReadAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetNicknameAsync(string nodeId, string? nickname, CancellationToken ct = default)
    {
        var normalized = Normalize(nickname);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (normalized is null)
            {
                if (_nicknames.Remove(nodeId))
                    await SaveAsync(ct).ConfigureAwait(false);
            }
            else
            {
                if (_nicknames.TryGetValue(nodeId, out var existing) && existing == normalized)
                    return;
                _nicknames[nodeId] = normalized;
                await SaveAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, nodeId);
    }

    /// <summary>Trims, caps the length and turns an empty result into "clear".</summary>
    public static string? Normalize(string? nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
            return null;
        var trimmed = nickname.Trim();
        if (trimmed.Length <= INicknameStore.MaxLength)
            return trimmed;

        var builder = new StringBuilder();
        var taken = 0;
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (taken++ >= INicknameStore.MaxLength)
                break;
            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
            return new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            await using var stream = File.OpenRead(_path);
            var stored = await JsonSerializer
                .DeserializeAsync<Dictionary<string, string>>(stream, JsonOptions, ct)
                .ConfigureAwait(false);
            if (stored is null)
                return new Dictionary<string, string>(StringComparer.Ordinal);

            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (nodeId, nickname) in stored)
            {
                if (string.IsNullOrEmpty(nodeId))
                    continue;
                if (Normalize(nickname) is { } value)
                    clean[nodeId] = value;
            }

            return clean;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken file must not stop the app; the user can set the nicknames again.
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        var temp = _path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, _nicknames, JsonOptions, ct).ConfigureAwait(false);
        File.Move(temp, _path, overwrite: true);
    }
}

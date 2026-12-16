using System.Text.Json;

namespace LanMessenger.Core.Emoji;

/// <summary>
/// The last used emoji, shown in the picker's "Recent" row. Stored in its own file in the app data
/// folder, next to settings.json but separate from it, so a corrupt recent list can never stop the
/// settings or the app from loading.
/// </summary>
public sealed class RecentEmojiStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public RecentEmojiStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, "recent-emoji.json");
    }

    public async Task<IReadOnlyList<string>> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
                return [];
            var json = await File.ReadAllTextAsync(_path, ct).ConfigureAwait(false);
            var entries = JsonSerializer.Deserialize<List<string>>(json);
            if (entries is null)
                return [];
            // Distinct in order, valid emoji only, capped at the recent limit.
            var seen = new HashSet<string>();
            return entries
                .Where(e => !string.IsNullOrEmpty(e) && seen.Add(e))
                .Take(EmojiCatalog.RecentLimit)
                .ToList();
        }
        // A corrupt or unreadable file must not stop the app: start from an empty list and let the
        // next Add overwrite the file.
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task AddAsync(string emoji, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(emoji))
            return;
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var recent = new List<string> { emoji };
            if (File.Exists(_path))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(_path, ct).ConfigureAwait(false);
                    var saved = JsonSerializer.Deserialize<List<string>>(json);
                    if (saved is not null)
                        recent.AddRange(saved);
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    // Ignore what is there and overwrite with the new list.
                }
            }

            var unique = new HashSet<string>();
            var trimmed = recent
                .Where(e => !string.IsNullOrEmpty(e) && unique.Add(e))
                .Take(EmojiCatalog.RecentLimit)
                .ToList();
            var output = JsonSerializer.Serialize(trimmed);
            await File.WriteAllTextAsync(_path, output, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The picker keeps working when the disk is not writable; the list just stays empty.
        }
        finally
        {
            _lock.Release();
        }
    }
}

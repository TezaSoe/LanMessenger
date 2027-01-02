using System.Text.Json;

namespace LanMessenger.Core.Security;

/// <summary>The public key a peer showed at the first contact.</summary>
public sealed record RememberedKey(string NodeId, string KeyId, DateTimeOffset FirstSeenUtc);

/// <summary>
/// peer-keys.json: which key belongs to which node id. Apart from known-peers.json on purpose: that file
/// can be rebuilt and starts empty when it is damaged, but losing the keys in silence would make
/// everybody a first contact again.
/// </summary>
public sealed class PeerKeyStore
{
    public const string FileName = "peer-keys.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, RememberedKey> _keys = new(StringComparer.Ordinal);

    private PeerKeyStore(string path, TimeProvider clock)
    {
        _path = path;
        _clock = clock;
    }

    public static PeerKeyStore Load(string dataDirectory, TimeProvider? clock = null)
    {
        PrivateFiles.ProtectDirectory(dataDirectory);
        var store = new PeerKeyStore(Path.Combine(dataDirectory, FileName), clock ?? TimeProvider.System);
        if (!File.Exists(store._path))
            return store;
        try
        {
            foreach (var key in JsonSerializer.Deserialize<List<RememberedKey>>(PrivateFiles.Read(store._path), JsonOptions)
                                ?? throw new JsonException("no list"))
            {
                if (key is not { NodeId.Length: > 0, KeyId.Length: 64 })
                    throw new JsonException("incomplete entry");
                store._keys.Add(key.NodeId, key);
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new SecurityDataException(
                $"The list of the other computers' keys cannot be read: {store._path}\n\n" +
                "Without it LAN Messenger cannot notice when somebody pretends to be another computer. Restore the " +
                "file from a backup, or move it away to start with an empty list, and start LAN Messenger again.", ex);
        }
        return store;
    }

    public string? Find(string nodeId)
    {
        lock (_gate)
            return _keys.GetValueOrDefault(nodeId)?.KeyId;
    }

    /// <summary>
    /// True when the key is the remembered one, or when it is the first one of this peer, which is then
    /// remembered. False when another key is remembered: nothing may be sent or accepted.
    /// </summary>
    public bool Accept(string nodeId, string keyId)
    {
        lock (_gate)
        {
            if (_keys.TryGetValue(nodeId, out var known))
                return string.Equals(known.KeyId, keyId, StringComparison.Ordinal);

            _keys[nodeId] = new RememberedKey(nodeId, keyId, _clock.GetUtcNow());
            try
            {
                PrivateFiles.Write(_path, JsonSerializer.SerializeToUtf8Bytes(
                    _keys.Values.OrderBy(k => k.NodeId, StringComparer.Ordinal), JsonOptions));
            }
            catch
            {
                // Not saved means not remembered after a restart, so it does not count now either.
                _keys.Remove(nodeId);
                throw;
            }
            return true;
        }
    }
}

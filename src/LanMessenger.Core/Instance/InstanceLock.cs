using System.Text.Json;
using System.Text.Json.Serialization;

namespace LanMessenger.Core.Instance;

/// <summary>What the locked instance writes into its lock file, for diagnostics.</summary>
public sealed record InstanceInfo(
    [property: JsonPropertyName("processId")] int ProcessId,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("startedUtc")] DateTimeOffset StartedUtc);

/// <summary>
/// The single-instance lock: an exclusively opened file in the app data folder. The operating
/// system releases it when the process ends, so a crash never leaves a lock that blocks a restart.
/// </summary>
public sealed class InstanceLock : IDisposable
{
    private readonly FileStream _stream;

    private InstanceLock(FileStream stream, InstanceInfo info)
    {
        _stream = stream;
        Info = info;
    }

    public InstanceInfo Info { get; }

    /// <summary>Opens the lock exclusively; null when another instance holds it.</summary>
    public static InstanceLock? TryAcquire(string dataDirectory, InstanceInfo info)
    {
        Directory.CreateDirectory(dataDirectory);
        var path = InstanceEndpoints.LockFile(dataDirectory);

        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(info);
            stream.SetLength(0);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return new InstanceLock(stream, info);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Dispose() => _stream.Dispose();
}

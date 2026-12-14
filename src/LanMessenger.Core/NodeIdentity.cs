using System.Runtime.InteropServices;

namespace LanMessenger.Core;

public static class PlatformInfo
{
    public static string OsName =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Windows" :
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macOS" :
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "Linux" : "Unknown";

    public static string HostName => Environment.MachineName;
}

public sealed class NodeIdentity
{
    public string NodeId { get; }
    public string? LastKnownAddress { get; set; }

    private NodeIdentity(string nodeId) => NodeId = nodeId;

    public static NodeIdentity LoadOrCreate(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, "node-id.txt");
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (Guid.TryParse(existing, out var parsed))
                return new NodeIdentity(parsed.ToString("N"));
        }

        var id = Guid.NewGuid().ToString("N");
        File.WriteAllText(path, id);
        return new NodeIdentity(id);
    }
}

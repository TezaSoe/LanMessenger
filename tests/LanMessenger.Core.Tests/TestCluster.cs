using System.Net;
using System.Net.Sockets;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Storage;

namespace LanMessenger.Core.Tests;

public sealed class TestCluster : IAsyncDisposable
{
    private static readonly HashSet<int> Issued = [];
    private static readonly Lock PortGate = new();
    private readonly List<MessengerNode> _nodes = [];
    public string Root { get; }

    public TestCluster()
    {
        Root = Path.Combine(Path.GetTempPath(), "messenger-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>A loopback port the OS reports free, never handed out twice in this process.</summary>
    public static int NextHubPort() => ReserveFreePort(udp: false);

    public static int NextDiscoveryPort() => ReserveFreePort(udp: true);

    private static int ReserveFreePort(bool udp)
    {
        lock (PortGate)
        {
            while (true)
            {
                int port;
                if (udp)
                {
                    // Discovery binds 0.0.0.0, so probe every address it will claim.
                    using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                    port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
                }
                else
                {
                    // Kestrel uses ListenAnyIP ([::] dual mode); probing 127.0.0.1 missed ports
                    // already held on IPv6 and handed them out as free.
                    using var listener = new TcpListener(IPAddress.IPv6Any, 0);
                    listener.Server.DualMode = true;
                    listener.Start();
                    port = ((IPEndPoint)listener.LocalEndpoint!).Port;
                }

                if (Issued.Add(port))
                    return port;
            }
        }
    }

    public async Task<MessengerNode> AddNodeAsync(string name, int hubPort, int discoveryPort,
        IEnumerable<MessengerNode>? peers = null, string? lanKey = null, string? dataDir = null,
        TimeProvider? timeProvider = null, IMessageStore? messageStore = null,
        TimeSpan? heartbeatInterval = null)
    {
        var options = new MessengerOptions
        {
            UserName = name,
            GroupName = "Tests",
            HubPort = hubPort,
            DiscoveryPort = discoveryPort,
            DataDirectory = dataDir ?? Path.Combine(Root, name),
            DownloadDirectory = Path.Combine(dataDir ?? Path.Combine(Root, name), "Downloads"),
            EnableBroadcast = false,
            HeartbeatInterval = heartbeatInterval ?? TimeSpan.FromMilliseconds(150),
            PeerTimeout = TimeSpan.FromSeconds(2),
            LanKey = lanKey,
            AppVersion = "test",
            TimeProvider = timeProvider ?? TimeProvider.System
        };
        foreach (var peer in peers ?? [])
            options.UnicastTargets.Add($"127.0.0.1:{peer.Options.DiscoveryPort}");

        var node = await MessengerNode.CreateAsync(options, settingsStore: null, messageStore: messageStore);
        _nodes.Add(node);
        return node;
    }

    public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(50);
        }
        return condition();
    }

    public static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return true;
            await Task.Delay(50);
        }
        return await condition();
    }

    public static async Task<T?> WaitForAsync<T>(Action<Action<T>> subscribe, int timeoutMs = 10000) where T : class
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        subscribe(value => tcs.TrySetResult(value));
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        return completed == tcs.Task ? await tcs.Task : null;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var node in _nodes)
        {
            try { await node.DisposeAsync(); } catch { }
        }
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}

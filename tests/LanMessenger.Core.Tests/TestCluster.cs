using System.Net;
using System.Net.Sockets;
using LanMessenger.Core;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Presence;
using LanMessenger.Core.Session;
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
        TimeSpan? heartbeatInterval = null, IIdleTimeSource? idleTimeSource = null,
        ISessionSource? sessionSource = null, TimeSpan hubPortWait = default)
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
            // Not shorter than in the app: a busy CI machine can stand still for seconds, and an expired
            // peer loses its connection in the middle of a call. Tests about expiry move a fake clock.
            PeerTimeout = TimeSpan.FromSeconds(15),
            // A busy CI machine can need more than the app's 5 seconds for a loopback connect.
            ConnectTimeout = TimeSpan.FromSeconds(30),
            LanKey = lanKey,
            AppVersion = "test",
            TimeProvider = timeProvider ?? TimeProvider.System,
            IdleTimeSource = idleTimeSource,
            SessionSource = sessionSource,
            HubPortWait = hubPortWait
        };
        foreach (var peer in peers ?? [])
            options.UnicastTargets.Add($"127.0.0.1:{peer.Options.DiscoveryPort}");

        var node = await MessengerNode.CreateAsync(options, settingsStore: null, messageStore: messageStore);
        _nodes.Add(node);
        return node;
    }

    /// <summary>
    /// Makes <paramref name="node"/> send its heartbeats to <paramref name="peer"/>. AddNodeAsync only
    /// points the new node at the older ones, so without this the new node hears from an older one
    /// once (the answer to its hello) and lists it as offline when <c>PeerTimeout</c> has passed.
    /// </summary>
    public static void AnnounceTo(MessengerNode node, MessengerNode peer)
    {
        var target = $"127.0.0.1:{peer.Options.DiscoveryPort}";
        if (!node.Options.UnicastTargets.Contains(target))
            node.Options.UnicastTargets.Add(target);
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

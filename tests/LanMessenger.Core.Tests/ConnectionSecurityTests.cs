using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LanMessenger.Core.Hosting;
using LanMessenger.Core.Models;
using LanMessenger.Core.Security;
using Xunit;

namespace LanMessenger.Core.Tests;

/// <summary>Attacks on the connection between two nodes, and what must be left of them: nothing.</summary>
public class ConnectionSecurityTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("a shared key")]
    public async Task A_message_arrives_and_cannot_be_read_on_the_way(string? lanKey)
    {
        await using var cluster = new TestCluster();
        var (alice, bob) = await PairAsync(cluster, lanKey, lanKey);
        await using var wire = new Relay(bob.Options.HubPort);
        await alice.Connections.DropAsync(bob.Self.NodeId);
        alice.Peers.Upsert(Through(bob, wire.Port));

        var received = TestCluster.WaitForAsync<ChatMessage>(done => bob.MessageReceived += (_, m) => done(m));
        await alice.SendTextAsync([bob.Self.NodeId], "the secret recipe");

        Assert.Equal("the secret recipe", (await received)?.Text);
        var seen = wire.FromClient();
        Assert.True(seen.Length > 200);
        var text = Encoding.Latin1.GetString(seen);
        Assert.DoesNotContain("secret recipe", text);
        Assert.DoesNotContain("GET ", text);
        Assert.Equal(0x16, seen[0]); // a TLS handshake record
    }

    [Theory]
    [InlineData("one key", "another key")]
    [InlineData("one key", null)]
    [InlineData(null, "one key")]
    public async Task Different_LAN_keys_stop_everything_and_the_user_hears_why(string? aliceKey, string? bobKey)
    {
        await using var cluster = new TestCluster();
        var (alice, bob) = await PairAsync(cluster, aliceKey, bobKey);
        var got = new ConcurrentQueue<ChatMessage>();
        bob.MessageReceived += (_, m) => got.Enqueue(m);

        Assert.Equal("The LAN key here and the one of Bob do not match.", await FailureAsync(alice, bob));
        Assert.Empty(got);
        // Nobody is remembered on the strength of a failed check.
        Assert.Empty(RememberedBy(alice));
        Assert.Empty(RememberedBy(bob));
    }

    [Fact]
    public async Task A_changed_key_is_refused_in_both_directions_and_after_a_restart()
    {
        await using var cluster = new TestCluster();
        var (alice, bob) = await PairAsync(cluster);
        var received = TestCluster.WaitForAsync<ChatMessage>(done => bob.MessageReceived += (_, m) => done(m));
        await alice.SendTextAsync([bob.Self.NodeId], "hello");
        Assert.NotNull(await received);

        var bobFolder = bob.Options.DataDirectory;
        await bob.DisposeAsync();
        File.Delete(Path.Combine(bobFolder, IdentityKey.FileName));
        var changed = await AddAsync(cluster, "Bob", dataDir: bobFolder);
        Know(alice, changed);
        var got = new ConcurrentQueue<ChatMessage>();
        changed.MessageReceived += (_, m) => got.Enqueue(m);

        Assert.Equal("The security key of Bob has changed, so nothing was sent or received.", await FailureAsync(alice, changed));

        var aliceFolder = alice.Options.DataDirectory;
        await alice.DisposeAsync();
        alice = await AddAsync(cluster, "Alice", dataDir: aliceFolder);
        Know(alice, changed);
        alice.MessageReceived += (_, m) => got.Enqueue(m);
        Assert.Contains("has changed", await FailureAsync(alice, changed));
        Assert.Equal("Alice does not accept this computer, because its security key has changed.", await FailureAsync(changed, alice));
        Assert.Empty(got);
    }

    [Fact]
    public async Task Somebody_with_a_key_of_his_own_cannot_use_the_node_id_of_a_known_peer()
    {
        await using var cluster = new TestCluster();
        var (alice, bob) = await PairAsync(cluster);
        await alice.SendTextAsync([bob.Self.NodeId], "first contact");
        Assert.NotEmpty(RememberedBy(bob));

        using var mallory = TestPeer.Create(cluster, "Mallory", nodeId: alice.Self.NodeId);
        var refused = await RefusedAsync(() => mallory.Connector.ConnectAsync(TestPeer.InfoOf(bob), default));
        Assert.Equal(PeerRefusal.KeyChanged, refused.Reason);

        // The real Alice is not shut out by it.
        var received = TestCluster.WaitForAsync<ChatMessage>(done => bob.MessageReceived += (_, m) => done(m));
        await alice.Connections.DropAsync(bob.Self.NodeId);
        await alice.SendTextAsync([bob.Self.NodeId], "still me");
        Assert.Equal("still me", (await received)?.Text);
    }

    [Fact]
    public async Task A_node_that_was_never_announced_is_refused_and_not_remembered()
    {
        await using var cluster = new TestCluster();
        var bob = await AddAsync(cluster, "Bob");
        using var stranger = TestPeer.Create(cluster, "Stranger");
        var refused = await RefusedAsync(() => stranger.Connector.ConnectAsync(TestPeer.InfoOf(bob), default));
        Assert.Equal(PeerRefusal.Unknown, refused.Reason);
        Assert.Empty(RememberedBy(bob));
    }

    [Fact]
    public async Task With_a_LAN_key_a_man_in_the_middle_fails_at_the_first_contact()
    {
        await using var cluster = new TestCluster();
        var bob = await AddAsync(cluster, "Bob", "key");
        using var alice = TestPeer.Create(cluster, "Alice", "key");
        using var mallory = TestPeer.Create(cluster, "Mallory");
        bob.Peers.Upsert(alice.Info);

        await using (var middle = new Relay(bob.Options.HubPort, mallory.Key.Certificate, mallory.Key.Certificate))
        {
            var refused = await RefusedAsync(() => alice.Connector.ConnectAsync(TestPeer.InfoOf(bob, middle.Port), default));
            Assert.Equal(PeerRefusal.LanKey, refused.Reason);
        }
        await using var direct = await alice.Connector.ConnectAsync(TestPeer.InfoOf(bob), default);
        Assert.True(direct.CanWrite);
    }

    [Fact]
    public async Task Without_a_LAN_key_a_man_in_the_middle_fails_once_the_key_is_known()
    {
        await using var cluster = new TestCluster();
        var bob = await AddAsync(cluster, "Bob");
        using var alice = TestPeer.Create(cluster, "Alice");
        using var mallory = TestPeer.Create(cluster, "Mallory");
        bob.Peers.Upsert(alice.Info);
        await (await alice.Connector.ConnectAsync(TestPeer.InfoOf(bob), default)).DisposeAsync();

        await using var middle = new Relay(bob.Options.HubPort, mallory.Key.Certificate, mallory.Key.Certificate);
        var refused = await RefusedAsync(() => alice.Connector.ConnectAsync(TestPeer.InfoOf(bob, middle.Port), default));
        Assert.Equal(PeerRefusal.KeyChanged, refused.Reason);
    }

    [Fact]
    public async Task A_recorded_check_is_useless_even_with_the_stolen_private_key()
    {
        await using var cluster = new TestCluster();
        var bob = await AddAsync(cluster, "Bob", "key");
        using var alice = TestPeer.Create(cluster, "Alice", "key");
        bob.Peers.Upsert(alice.Info);
        var bobFolder = bob.Options.DataDirectory;
        byte[] recorded;
        using (var bobKey = CopyOfKey(cluster, bobFolder))
        await using (var tap = new Relay(bob.Options.HubPort, bobKey.Certificate, alice.Key.Certificate))
        {
            await (await alice.Connector.ConnectAsync(TestPeer.InfoOf(bob, tap.Port), default)).DisposeAsync();
            recorded = tap.FromClient();
        }
        Assert.Equal(ConnectionCheck.HelloSize + ConnectionCheck.ProofSize, recorded.Length);

        var answer = await SendRawAsync(bob.Options.HubPort, alice.Key.Certificate, [.. recorded, .. HealthRequest]);
        // His hello, his proof, then the refusal. No "done" and no HTTP.
        Assert.Equal([0, (byte)PeerRefusal.LanKey], answer[(ConnectionCheck.HelloSize + ConnectionCheck.ProofSize)..]);
    }

    [Fact]
    public async Task HTTP_without_the_check_gets_no_answer()
    {
        await using var cluster = new TestCluster();
        var bob = await AddAsync(cluster, "Bob");
        using var mallory = TestPeer.Create(cluster, "Mallory");

        Assert.DoesNotContain(bob.Self.NodeId, Encoding.Latin1.GetString(
            await SendRawAsync(bob.Options.HubPort, mallory.Key.Certificate, HealthRequest)));
        Assert.DoesNotContain(bob.Self.NodeId, Encoding.Latin1.GetString(
            await SendRawAsync(bob.Options.HubPort, null, HealthRequest)));
    }

    [Fact]
    public async Task Old_TLS_and_a_missing_certificate_are_refused()
    {
        await using var cluster = new TestCluster();
        var bob = await AddAsync(cluster, "Bob");
        using var mallory = TestPeer.Create(cluster, "Mallory");
#pragma warning disable SYSLIB0039, CA5397 // the point of the test
        Assert.NotNull(await Record.ExceptionAsync(() =>
            SendRawAsync(bob.Options.HubPort, mallory.Key.Certificate, HealthRequest, SslProtocols.Tls11)));
#pragma warning restore SYSLIB0039, CA5397
        var answer = Array.Empty<byte>();
        var error = await Record.ExceptionAsync(async () =>
            answer = await SendRawAsync(bob.Options.HubPort, mallory.Key.Certificate, HealthRequest, sendCertificate: false));
        Assert.True(error is not null || answer.Length == 0);
    }

    [Theory]
    [InlineData(TlsCipherSuite.TLS_RSA_WITH_AES_128_GCM_SHA256)]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA)]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA384)]
    [InlineData(TlsCipherSuite.TLS_NULL_WITH_NULL_NULL)]
    public void A_weak_cipher_suite_is_refused(TlsCipherSuite suite) =>
        Assert.Throws<AuthenticationException>(() => SecureConnector.RequireStrongSuite(suite));

    [Fact]
    public async Task A_peer_without_encryption_is_never_talked_to_in_plain_text()
    {
        using var old = new TcpListener(IPAddress.Loopback, 0);
        old.Start();
        var heard = new MemoryStream();
        var server = Task.Run(async () =>
        {
            using var client = await old.AcceptTcpClientAsync();
            var buffer = new byte[4096];
            heard.Write(buffer, 0, await client.GetStream().ReadAsync(buffer));
            await client.GetStream().WriteAsync("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
        });
        await using var cluster = new TestCluster();
        using var alice = TestPeer.Create(cluster, "Alice");
        var bob = new PeerInfo
        {
            NodeId = Guid.NewGuid().ToString("N"), UserName = "Bob", HostName = "old-pc", AppVersion = "1.2.0",
            Addresses = ["127.0.0.1"], HubPort = ((IPEndPoint)old.LocalEndpoint).Port
        };

        var refused = await RefusedAsync(() => alice.Connector.ConnectAsync(bob, default));
        Assert.Equal(PeerRefusal.NotEncrypted, refused.Reason);
        Assert.Equal("Bob has an older LAN Messenger without encryption. Update it on that computer.", refused.Message);
        await server;
        Assert.Equal(0x16, heard.ToArray()[0]);
    }

    [Fact]
    public void The_proof_covers_everything_both_sides_saw()
    {
        byte[] lanKey = SHA256.HashData("key"u8), hello = RandomNumberGenerator.GetBytes(50), other = RandomNumberGenerator.GetBytes(50);
        string a = new('A', 64), b = new('B', 64);
        byte[] Proof(byte[]? key = null, bool client = true, string? ck = null, string? sk = null, byte[]? ch = null, byte[]? sh = null,
            SslProtocols protocol = SslProtocols.Tls13, TlsCipherSuite suite = TlsCipherSuite.TLS_AES_128_GCM_SHA256) =>
            ConnectionCheck.Proof(key ?? lanKey, client, ck ?? a, sk ?? b, ch ?? hello, sh ?? other, protocol, suite);

        var normal = Proof();
        Assert.Equal(normal, Proof());
        Assert.All(new[]
        {
            Proof(key: SHA256.HashData("other"u8)), Proof(client: false), Proof(ck: b), Proof(sk: a), Proof(ch: other), Proof(sh: hello),
            Proof(protocol: SslProtocols.Tls12), Proof(suite: TlsCipherSuite.TLS_AES_256_GCM_SHA384)
        }, changed => Assert.NotEqual(normal, changed));
    }

    [Fact]
    public async Task Nothing_secret_reaches_the_logs()
    {
        await using var cluster = new TestCluster();
        const string lanKey = "log-me-not-4711";
        var (alice, bob) = await PairAsync(cluster, lanKey, lanKey);
        var source = Path.Combine(cluster.Root, "file.txt");
        await File.WriteAllTextAsync(source, "content");
        var offered = TestCluster.WaitForAsync<Hubs.FileOfferDto>(done => bob.FileOfferReceived += (_, o) => done(o));
        await alice.SendFilesAsync([bob.Self.NodeId], [source]);
        var offer = (await offered)!;
        var done = TestCluster.WaitForAsync<Hubs.TransferProgress>(d => bob.TransferProgressChanged += (_, p) => { if (p.State == "completed") d(p); });
        await bob.AcceptFileOfferAsync(offer.TransferId);
        Assert.NotNull(await done);
        using var wrong = TestPeer.Create(cluster, "Mallory", "wrong-key-4712");
        bob.Peers.Upsert(wrong.Info);
        await RefusedAsync(() => wrong.Connector.ConnectAsync(TestPeer.InfoOf(bob), default));
        await alice.DisposeAsync();
        await bob.DisposeAsync();

        var logs = string.Concat(Directory.GetFiles(cluster.Root, "*.log", SearchOption.AllDirectories).Select(ReadOpenFile));
        Assert.Contains("Refused connection", logs);
        Assert.DoesNotContain(lanKey, logs);
        Assert.DoesNotContain("wrong-key-4712", logs);
        Assert.DoesNotContain(offer.Files[0].AccessToken, logs);
        foreach (var folder in new[] { alice, bob }.Select(n => n.Options.DataDirectory))
        {
            var key = File.ReadAllBytes(Path.Combine(folder, IdentityKey.FileName));
            Assert.DoesNotContain(Convert.ToBase64String(key)[..40], logs);
            Assert.DoesNotContain(Convert.ToHexString(key)[..40], logs, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static readonly byte[] HealthRequest = Encoding.ASCII.GetBytes(
        "GET /health HTTP/1.1\r\nHost: x\r\nConnection: close\r\nX-Filler: " + new string('x', 200) + "\r\n\r\n");

    private static Task<MessengerNode> AddAsync(TestCluster cluster, string name, string? lanKey = null, string? dataDir = null) =>
        cluster.AddNodeAsync(name, TestCluster.NextHubPort(), TestCluster.NextDiscoveryPort(), lanKey: lanKey, dataDir: dataDir);

    /// <summary>Two nodes that list each other, without discovery, which would hide one with another LAN key.</summary>
    private static async Task<(MessengerNode Alice, MessengerNode Bob)> PairAsync(TestCluster cluster,
        string? aliceKey = null, string? bobKey = null)
    {
        var alice = await AddAsync(cluster, "Alice", aliceKey);
        var bob = await AddAsync(cluster, "Bob", bobKey);
        Know(alice, bob);
        return (alice, bob);
    }

    private static void Know(MessengerNode one, MessengerNode other)
    {
        one.Peers.Upsert(Through(other, other.Options.HubPort));
        other.Peers.Upsert(Through(one, one.Options.HubPort));
    }

    /// <summary>The announcement of a node, from the future, so that it does not expire during the test.</summary>
    private static PeerInfo Through(MessengerNode node, int port) =>
        TestPeer.InfoOf(node, port) with { LastSeenUtc = DateTimeOffset.UtcNow.AddHours(1) };

    private static async Task<string?> FailureAsync(MessengerNode from, MessengerNode to)
    {
        var changes = new ConcurrentQueue<MessageStateChanged>();
        void Collect(object? _, MessageStateChanged change) => changes.Enqueue(change);
        from.MessageStateChanged += Collect;
        var sent = Assert.Single(await from.SendTextAsync([to.Self.NodeId], "must not arrive"));
        for (var i = 0; i < 5; i++)
            await from.RetryPendingAsync();
        from.MessageStateChanged -= Collect;
        return Assert.Single(changes, c => c.MessageId == sent.Id && c.State == MessageState.Failed).Reason;
    }

    private static async Task<PeerRefusedException> RefusedAsync(Func<Task<Stream>> connect) =>
        Assert.IsType<PeerRefusedException>(await Record.ExceptionAsync(connect));

    private static string RememberedBy(MessengerNode node)
    {
        var path = Path.Combine(node.Options.DataDirectory, PeerKeyStore.FileName);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    /// <summary>The log writer keeps its file open until the process ends; File.ReadAllText refuses that on Windows.</summary>
    private static string ReadOpenFile(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }

    /// <summary>The stolen key file, opened in another folder.</summary>
    private static IdentityKey CopyOfKey(TestCluster cluster, string from)
    {
        var folder = Path.Combine(cluster.Root, "stolen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(from, IdentityKey.FileName), Path.Combine(folder, IdentityKey.FileName));
        return IdentityKey.LoadOrCreate(folder);
    }

    /// <summary>Sends bytes over TLS (or plain TCP without a certificate) and returns all that comes back.</summary>
    private static async Task<byte[]> SendRawAsync(int port, X509Certificate2? certificate, byte[] bytes,
        SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13, bool sendCertificate = true)
    {
        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        Stream stream = tcp.GetStream();
        if (certificate is not null)
        {
            var tls = new SslStream(stream);
            await tls.AuthenticateAsClientAsync(ClientOptions(sendCertificate ? certificate : null, protocols));
            stream = tls;
        }
        var all = new MemoryStream();
        try
        {
            await stream.WriteAsync(bytes);
            await stream.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (IOException) { /* closed hard: what came before counts */ }
        return all.ToArray();
    }

    private static SslClientAuthenticationOptions ClientOptions(X509Certificate2? certificate,
        SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13)
    {
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = "x",
            EnabledSslProtocols = protocols,
            RemoteCertificateValidationCallback = (_, _, _, _) => true
        };
        if (certificate is not null)
        {
            options.ClientCertificates = [certificate];
            options.LocalCertificateSelectionCallback = (_, _, _, _, _) => certificate;
        }
        return options;
    }

    /// <summary>
    /// Passes one connection on and keeps what the client sent. With certificates it ends TLS on both
    /// sides (a man in the middle), without it sees the bytes as they are on the network.
    /// </summary>
    private sealed class Relay : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly MemoryStream _fromClient = new();

        public Relay(int serverPort, X509Certificate2? towardsClient = null, X509Certificate2? towardsServer = null)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                        _ = PassAsync(await _listener.AcceptTcpClientAsync(), serverPort, towardsClient, towardsServer);
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
            });
        }

        public int Port { get; }

        private async Task PassAsync(TcpClient client, int serverPort, X509Certificate2? towardsClient, X509Certificate2? towardsServer)
        {
            using var server = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                using (client)
                {
                    await server.ConnectAsync(IPAddress.Loopback, serverPort);
                    Stream left = client.GetStream(), right = server.GetStream();
                    if (towardsClient is not null)
                    {
                        var tls = new SslStream(left);
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = towardsClient,
                            ClientCertificateRequired = true,
                            RemoteCertificateValidationCallback = (_, _, _, _) => true
                        });
                        left = tls;
                        tls = new SslStream(right);
                        await tls.AuthenticateAsClientAsync(ClientOptions(towardsServer));
                        right = tls;
                    }
                    await Task.WhenAny(PumpAsync(left, right, _fromClient), PumpAsync(right, left, null));
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or ObjectDisposedException) { }
        }

        private static async Task PumpAsync(Stream from, Stream to, MemoryStream? copy)
        {
            var buffer = new byte[16384];
            int read;
            while ((read = await from.ReadAsync(buffer)) > 0)
            {
                if (copy is not null)
                {
                    lock (copy)
                        copy.Write(buffer, 0, read);
                }
                await to.WriteAsync(buffer.AsMemory(0, read));
            }
        }

        public byte[] FromClient()
        {
            lock (_fromClient)
                return _fromClient.ToArray();
        }

        public ValueTask DisposeAsync()
        {
            _listener.Stop();
            return ValueTask.CompletedTask;
        }
    }
}

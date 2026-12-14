using System.Text;
using Microsoft.Extensions.Logging;
using LanMessenger.Core.Diagnostics;
using LanMessenger.Core.Discovery;
using LanMessenger.Core.Instance;
using LanMessenger.Core.Security;
using LanMessenger.Core.Transfers;
using Xunit;

namespace LanMessenger.Core.Tests;

public class UnitTests
{
    private static DiscoveryAnnouncement Sample() => new()
    {
        Type = "hello",
        NodeId = "abc123",
        UserName = "Ada",
        HostName = "box",
        GroupName = "Tests",
        Os = "Linux",
        HubPort = 2426,
        AppVersion = "2.0",
        Addresses = ["10.0.0.5"],
        TimestampUnix = 1_700_000_000
    };

    [Fact]
    public void Discovery_packet_roundtrips_with_key()
    {
        var auth = new LanKeyAuthenticator("s3cret");
        var bytes = DiscoveryPacketCodec.Encode(Sample(), auth);

        Assert.True(DiscoveryPacketCodec.TryDecode(bytes, auth, out var parsed));
        Assert.Equal("abc123", parsed.NodeId);
        Assert.Equal(2426, parsed.HubPort);
    }

    [Fact]
    public void Discovery_packet_rejects_tampering_and_wrong_key()
    {
        var auth = new LanKeyAuthenticator("s3cret");
        var bytes = DiscoveryPacketCodec.Encode(Sample(), auth);
        var text = Encoding.UTF8.GetString(bytes).Replace("Ada", "Eve");

        Assert.False(DiscoveryPacketCodec.TryDecode(Encoding.UTF8.GetBytes(text), auth, out _));
        Assert.False(DiscoveryPacketCodec.TryDecode(bytes, new LanKeyAuthenticator("other"), out _));
        Assert.False(DiscoveryPacketCodec.TryDecode(bytes, new LanKeyAuthenticator(null), out _));
    }

    [Fact]
    public void Discovery_packet_works_without_key()
    {
        var auth = new LanKeyAuthenticator(null);
        var bytes = DiscoveryPacketCodec.Encode(Sample(), auth);
        Assert.True(DiscoveryPacketCodec.TryDecode(bytes, auth, out _));
    }

    [Fact]
    public void Connection_signatures_expire()
    {
        var auth = new LanKeyAuthenticator("k");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = auth.BuildConnectionSignature("node", now);

        Assert.True(auth.VerifyConnectionSignature("node", now, sig));
        Assert.False(auth.VerifyConnectionSignature("node", now - 301, sig));
        Assert.False(auth.VerifyConnectionSignature("other", now, sig));
    }

    [Fact]
    public void Without_a_key_a_peer_whose_clock_is_days_off_still_connects()
    {
        // The real-machine bug: a Windows clock 3.4 days behind was refused by the hub although no
        // LAN key was set, so the timestamp guarded nothing and only broke messaging.
        var auth = new LanKeyAuthenticator(null);
        var threeDaysBehind = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3 * 86400;

        var connection = auth.VerifyConnection("node", threeDaysBehind.ToString(), "");
        Assert.True(connection.Ok);
        Assert.Null(connection.Reason);
        Assert.True(auth.VerifyConnectionSignature("node", threeDaysBehind, ""));
        Assert.True(auth.VerifyDownloadSignature("node", threeDaysBehind, ""));
    }

    [Fact]
    public void With_a_key_clock_skew_is_rejected_and_the_reason_says_how_far_off()
    {
        var auth = new LanKeyAuthenticator("k");
        var threeDaysBehind = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3 * 86400;
        var sig = auth.BuildConnectionSignature("node", threeDaysBehind);

        // A valid signature does not help: the timestamp bounds its replay, so the connection is refused.
        var connection = auth.VerifyConnection("node", threeDaysBehind.ToString(), sig);

        Assert.False(connection.Ok);
        Assert.Equal(AuthFailure.ClockSkew, connection.Failure);
        Assert.InRange(connection.SkewSeconds, -3 * 86400 - 60, -3 * 86400 + 60);
        Assert.Contains("clock skew", connection.Reason);
        Assert.Contains("behind", connection.Reason);
        Assert.False(auth.VerifyDownloadSignature("node", threeDaysBehind, auth.BuildDownloadSignature("node", threeDaysBehind)));
    }

    [Fact]
    public void With_a_key_a_small_skew_is_accepted()
    {
        var auth = new LanKeyAuthenticator("k");
        var twoMinutesAgo = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 120;
        var sig = auth.BuildConnectionSignature("node", twoMinutesAgo);

        Assert.True(auth.VerifyConnection("node", twoMinutesAgo.ToString(), sig).Ok);

        var wrongSignature = auth.VerifyConnection("node", twoMinutesAgo.ToString(), "not-the-signature");
        Assert.Equal(AuthFailure.BadSignature, wrongSignature.Failure);
        Assert.False(string.IsNullOrWhiteSpace(wrongSignature.Reason));
    }

    [Fact]
    public void With_a_key_a_missing_timestamp_is_rejected()
    {
        var connection = new LanKeyAuthenticator("k").VerifyConnection("node", null, "");

        Assert.Equal(AuthFailure.MissingTimestamp, connection.Failure);
        Assert.Contains("timestamp", connection.Reason);
    }

    [Theory]
    [InlineData("../../etc/passwd", true)]
    [InlineData("..\\..\\Windows\\win.ini", true)]
    [InlineData("/etc/passwd", true)]
    [InlineData("a/../../b.txt", true)]
    [InlineData("folder/file.txt", false)]
    [InlineData("folder/sub/file.txt", false)]
    public void SafeCombine_never_escapes_root(string relative, bool escapes)
    {
        var root = Path.Combine(Path.GetTempPath(), "safecombine-" + Guid.NewGuid().ToString("N"));
        if (escapes)
            Assert.ThrowsAny<Exception>(() => FileTransferService.SafeCombine(root, relative));
        else
        {
            var result = FileTransferService.SafeCombine(root, relative);
            Assert.StartsWith(Path.GetFullPath(root), result);
        }
    }

    [Fact]
    public void SanitizeSegment_removes_invalid_characters()
    {
        Assert.Equal("a_b_c__", FileTransferService.SanitizeSegment("a:b/c*?"));
        Assert.Equal("unknown", FileTransferService.SanitizeSegment("   "));
    }

    private sealed class TempProfile : IDisposable
    {
        public TempProfile()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lm-instance-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // Best effort; the temp folder is disposable.
            }
        }
    }

    [Fact]
    public void Instance_lock_is_exclusive_and_released_on_dispose()
    {
        using var profile = new TempProfile();
        var info = new InstanceInfo(1, "1.0", DateTimeOffset.UnixEpoch);

        var first = InstanceLock.TryAcquire(profile.Path, info);
        Assert.NotNull(first);

        Assert.Null(InstanceLock.TryAcquire(profile.Path, info));

        first!.Dispose();
        using var second = InstanceLock.TryAcquire(profile.Path, info);
        Assert.NotNull(second);
    }

    [Fact]
    public async Task Second_instance_shows_the_running_one_instead_of_starting()
    {
        using var profile = new TempProfile();
        var commands = new List<InstanceCommand>();
        await using var server = new InstanceServer(profile.Path, command =>
        {
            lock (commands)
                commands.Add(command);
            return new InstanceReply(true, "1.2.3", ProcessId: 99);
        });
        server.Start();
        using var held = InstanceLock.TryAcquire(profile.Path, new InstanceInfo(99, "1.2.3", DateTimeOffset.UnixEpoch));
        Assert.NotNull(held);

        var asked = new List<RunningInstance>();
        var result = await InstanceGuard.AcquireAsync(profile.Path, "2.0", instance =>
        {
            asked.Add(instance);
            return Task.FromResult(InstanceAction.Show);
        });

        Assert.False(result.ShouldStart);
        Assert.Null(result.Lock);
        Assert.Equal(InstanceAction.Show, result.Action);
        Assert.Null(result.Message);
        var running = Assert.Single(asked);
        Assert.Equal("1.2.3", running.Version);
        Assert.Equal(99, running.ProcessId);
        Assert.Contains(InstanceCommand.Show, commands);
    }

    [Fact]
    public async Task Restart_waits_until_the_running_instance_lets_go_of_the_lock()
    {
        using var profile = new TempProfile();
        var info = new InstanceInfo(99, "1.2.3", DateTimeOffset.UnixEpoch);
        InstanceLock? held = null;
        InstanceServer? server = null;
        server = new InstanceServer(profile.Path, command =>
        {
            if (command == InstanceCommand.Shutdown)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(300);
                    await server!.DisposeAsync();
                    held?.Dispose();
                });
            }
            return new InstanceReply(true, "1.2.3", ProcessId: 99);
        });
        server.Start();
        held = InstanceLock.TryAcquire(profile.Path, info);
        Assert.NotNull(held);

        try
        {
            var result = await InstanceGuard.AcquireAsync(profile.Path, "2.0",
                _ => Task.FromResult(InstanceAction.Restart), releaseTimeout: TimeSpan.FromSeconds(10));

            Assert.True(result.ShouldStart);
            Assert.Null(result.Action);
            result.Lock!.Dispose();
        }
        finally
        {
            held?.Dispose();
            await server.DisposeAsync();
        }
    }

    [Fact]
    public async Task Cancel_leaves_the_running_instance_alone()
    {
        using var profile = new TempProfile();
        await using var server = new InstanceServer(profile.Path, _ => new InstanceReply(true, "1.2.3", ProcessId: 99));
        server.Start();
        var info = new InstanceInfo(99, "1.2.3", DateTimeOffset.UnixEpoch);
        using var held = InstanceLock.TryAcquire(profile.Path, info);
        Assert.NotNull(held);

        var result = await InstanceGuard.AcquireAsync(profile.Path, "2.0", _ => Task.FromResult(InstanceAction.Cancel));

        Assert.False(result.ShouldStart);
        Assert.Equal(InstanceAction.Cancel, result.Action);
        Assert.Null(result.Message);
        Assert.Null(InstanceLock.TryAcquire(profile.Path, info));
    }

    [Fact]
    public async Task Lock_held_without_a_listener_reports_a_retry_message()
    {
        using var profile = new TempProfile();
        using var held = InstanceLock.TryAcquire(profile.Path, new InstanceInfo(99, "1.2.3", DateTimeOffset.UnixEpoch));
        Assert.NotNull(held);

        var asked = false;
        var result = await InstanceGuard.AcquireAsync(profile.Path, "2.0", _ =>
        {
            asked = true;
            return Task.FromResult(InstanceAction.Cancel);
        });

        Assert.False(result.ShouldStart);
        Assert.False(asked);
        Assert.NotNull(result.Message);
        Assert.Contains("another process", result.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Instance_client_returns_null_when_nothing_is_listening()
    {
        using var profile = new TempProfile();

        var reply = await InstanceClient.SendAsync(profile.Path, InstanceCommand.Ping,
            timeout: TimeSpan.FromMilliseconds(500));

        Assert.Null(reply);
    }

    [Fact]
    public void Startup_error_names_the_port_and_where_to_change_it()
    {
        var text = StartupError.Describe(
            new IOException("Failed to bind to address http://[::]:2426: address already in use."), 2426);

        Assert.Contains("2426", text);
        Assert.Contains("already using", text);
        Assert.Contains("Settings", text);
        Assert.Contains("Message port", text);
        var socket = new System.Net.Sockets.SocketException(
            (int)System.Net.Sockets.SocketError.AddressAlreadyInUse);
        Assert.True(StartupError.IsAddressInUse(new InvalidOperationException("outer", socket)));
        Assert.False(StartupError.IsAddressInUse(new InvalidOperationException("boom")));
    }

    [Fact]
    public void Port_in_use_error_suggests_quitting_an_older_lan_messenger()
    {
        // When port 2426 is taken, the message should point at an old version that has no
        // single-instance guard and may still sit in the tray (Windows) or menu bar (macOS).
        var text = StartupError.Describe(
            new IOException("Failed to bind to address http://[::]:2426: address already in use."), 2426);

        Assert.Contains("older LAN Messenger", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("single-instance", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("quit", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Log_files_roll_at_the_size_limit_and_only_the_newest_are_kept()
    {
        var directory = Path.Combine(Path.GetTempPath(), "messenger-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var provider = new FileLoggerProvider(directory, maxFileBytes: 2 * 1024, maxFiles: 3))
            {
                var logger = provider.CreateLogger("LanMessenger.Core.Tests");
                for (var i = 0; i < 300; i++)
                    logger.LogInformation("{Index} {Filler}", i, new string('x', 200));
            }

            var files = Directory.GetFiles(directory, "messenger-*.log");
            Assert.InRange(files.Length, 2, 3);
            Assert.All(files, file =>
                Assert.True(new FileInfo(file).Length <= 4 * 1024,
                    $"{Path.GetFileName(file)} is {new FileInfo(file).Length} bytes; the size cap did not roll it"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}

public class DefaultsTests
{
    [Fact]
    public void Discovery_group_and_data_folder_use_the_new_name()
    {
        Assert.Equal("LanMessenger", new MessengerOptions().GroupName);
        Assert.Equal("LanMessenger", new AppSettings().GroupName);
        Assert.EndsWith("LanMessenger", MessengerOptions.DefaultDataDirectory());
    }
}

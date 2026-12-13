using System.Text;
using Messenger.Core.Discovery;
using Messenger.Core.Security;
using Messenger.Core.Transfers;
using Xunit;

namespace Messenger.Core.Tests;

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
}

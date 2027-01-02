using System.Security.Cryptography;
using System.Text;
using LanMessenger.Core.Instance;
using LanMessenger.Core.Security;
using Xunit;

namespace LanMessenger.Core.Tests;

public sealed class IdentityKeyTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lan-messenger-key-" + Guid.NewGuid().ToString("N"));
    private string KeyPath => Path.Combine(_folder, IdentityKey.FileName);
    private string PeersPath => Path.Combine(_folder, PeerKeyStore.FileName);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void The_key_stays_the_same_after_a_restart_and_differs_between_nodes()
    {
        string first;
        using (var key = IdentityKey.LoadOrCreate(_folder))
        {
            first = key.KeyId;
            Assert.True(key.Certificate.HasPrivateKey);
            Assert.Equal("CN=LAN Messenger", key.Certificate.Subject);
        }
        using (var again = IdentityKey.LoadOrCreate(_folder))
            Assert.Equal(first, again.KeyId);
        using var other = IdentityKey.LoadOrCreate(Path.Combine(_folder, "other"));
        Assert.NotEqual(first, other.KeyId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a key")]
    public void A_damaged_key_is_reported_and_never_replaced(string content)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(KeyPath, content);

        var error = Assert.Throws<SecurityDataException>(() => IdentityKey.LoadOrCreate(_folder));

        Assert.Equal(content, File.ReadAllText(KeyPath));
        Assert.Contains(KeyPath, error.Message);
        Assert.Equal(error.Message, StartupError.Describe(error, 24701));
    }

    [Fact]
    public void Only_the_user_can_read_the_key_and_the_data_folder()
    {
        if (OperatingSystem.IsWindows())
            return;
        Directory.CreateDirectory(_folder);
        File.SetUnixFileMode(_folder, (UnixFileMode)0b111_101_101);
        IdentityKey.LoadOrCreate(_folder).Dispose();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(KeyPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_folder));

        // A copied or restored file may have lost its mode.
        File.SetUnixFileMode(KeyPath, (UnixFileMode)0b110_100_100);
        IdentityKey.LoadOrCreate(_folder).Dispose();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(KeyPath));
    }

    [Fact]
    public void On_Windows_the_file_is_encrypted_and_the_key_store_is_left_clean()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var name = WindowsKeyStore.NameFor(_folder);
        using (IdentityKey.LoadOrCreate(_folder))
        {
            Assert.True(WindowsKeyStore.Exists(name));
            using var plain = ECDsa.Create();
            Assert.ThrowsAny<CryptographicException>(() => plain.ImportPkcs8PrivateKey(File.ReadAllBytes(KeyPath), out _));
        }
        Assert.False(WindowsKeyStore.Exists(name));

        // A crash leaves the entry; another data folder's entry must survive the clean-up.
        var crashed = IdentityKey.LoadOrCreate(_folder);
        using var other = IdentityKey.LoadOrCreate(Path.Combine(_folder, "other"));
        Assert.NotNull(crashed);
        using (var restarted = IdentityKey.LoadOrCreate(_folder))
            Assert.Equal(crashed.KeyId, restarted.KeyId);
        Assert.False(WindowsKeyStore.Exists(name));
        Assert.True(WindowsKeyStore.Exists(WindowsKeyStore.NameFor(Path.Combine(_folder, "other"))));
    }

    [Fact]
    public void The_first_key_of_a_peer_is_remembered_and_another_one_is_refused_after_a_restart_too()
    {
        string a = new('A', 64), b = new('B', 64);
        var store = PeerKeyStore.Load(_folder);
        Assert.True(store.Accept("bob", a));
        Assert.True(store.Accept("bob", a));
        Assert.False(store.Accept("bob", b));

        var again = PeerKeyStore.Load(_folder);
        Assert.False(again.Accept("bob", b));
        Assert.Equal(a, again.Find("bob"));
        Assert.True(again.Accept("carol", b));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PeersPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[{\"NodeId\":\"bob\"}]")]
    public void A_damaged_list_of_keys_stops_the_start_instead_of_trusting_everybody_again(string content)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(PeersPath, Encoding.UTF8.GetBytes(content));
        Assert.Throws<SecurityDataException>(() => PeerKeyStore.Load(_folder));
        Assert.Equal(content, File.ReadAllText(PeersPath));
    }
}

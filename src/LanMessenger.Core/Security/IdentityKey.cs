using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace LanMessenger.Core.Security;

/// <summary>
/// The key pair that proves who this node is (ECDSA P-256), with a self-signed certificate around it
/// because TLS wants one. Only the key counts: the certificate is made again at every start, its name
/// and dates mean nothing, and peers remember the hash of the public key.
/// </summary>
public sealed class IdentityKey : IDisposable
{
    public const string FileName = "identity.key";

    private readonly Action? _release;

    private IdentityKey(X509Certificate2 certificate, Action? release)
    {
        Certificate = certificate;
        KeyId = KeyIdOf(certificate);
        _release = release;
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>SHA-256 of the public key (SubjectPublicKeyInfo) in hexadecimal digits. Not a secret.</summary>
    public string KeyId { get; }

    public static string KeyIdOf(X509Certificate2 certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    public static IdentityKey LoadOrCreate(string dataDirectory)
    {
        PrivateFiles.ProtectDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, FileName);
        using var key = ECDsa.Create();
        if (File.Exists(path))
        {
            byte[]? pkcs8 = null;
            try
            {
                pkcs8 = Unprotect(PrivateFiles.Read(path));
                key.ImportPkcs8PrivateKey(pkcs8, out _);
                if (key.ExportParameters(false).Curve.Oid.FriendlyName is not ("nistP256" or "ECDSA_P256"))
                    throw new CryptographicException("not a P-256 key");
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                throw new SecurityDataException(
                    $"The identity key of this computer cannot be read: {path}\n\n" +
                    "No new key was made, because the other computers would then warn that this one has changed. " +
                    "If the file came from another computer or user account, or cannot be restored, move it away and " +
                    "start LAN Messenger again. It then makes a new key.", ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pkcs8);
            }
        }
        else
        {
            key.GenerateKey(ECCurve.NamedCurves.nistP256);
            var pkcs8 = key.ExportPkcs8PrivateKey();
            try { PrivateFiles.Write(path, Protect(pkcs8)); }
            finally { CryptographicOperations.ZeroMemory(pkcs8); }
        }

        return Open(key, dataDirectory);
    }

    private static IdentityKey Open(ECDsa key, string dataDirectory)
    {
        // The name is the same for everybody: with TLS 1.2 it can be read on the network.
        var request = new CertificateRequest("CN=LAN Messenger", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UnixEpoch.AddYears(50), DateTimeOffset.UnixEpoch.AddYears(130));

        if (OperatingSystem.IsWindows())
        {
            // TLS on Windows takes a key only from the key store.
            var name = WindowsKeyStore.NameFor(dataDirectory);
            return new IdentityKey(WindowsKeyStore.Attach(made, key, name), () => WindowsKeyStore.Delete(name));
        }

        // macOS needs the key in a keychain; loading a PKCS#12 makes a temporary one without asking the user.
        var pfx = made.Export(X509ContentType.Pfx);
        try { return new IdentityKey(X509CertificateLoader.LoadPkcs12(pfx, null), null); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private static byte[] Protect(byte[] secret) =>
        OperatingSystem.IsWindows() ? WindowsDataProtection.Protect(secret) : secret;

    private static byte[] Unprotect(byte[] stored) =>
        OperatingSystem.IsWindows() ? WindowsDataProtection.Unprotect(stored) : stored;

    public void Dispose()
    {
        Certificate.Dispose();
        _release?.Invoke();
    }
}

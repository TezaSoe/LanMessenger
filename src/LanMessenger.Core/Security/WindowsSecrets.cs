using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace LanMessenger.Core.Security;

/// <summary>DPAPI for the current user: another account or another computer cannot decrypt the result.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsDataProtection
{
    private const int UiForbidden = 1;

    public static byte[] Protect(byte[] data) => Run(data, protect: true);

    public static byte[] Unprotect(byte[] data) => Run(data, protect: false);

    private static byte[] Run(byte[] data, bool protect)
    {
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        var output = default(Blob);
        try
        {
            var input = new Blob { Size = data.Length, Data = pinned.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref input, null, 0, 0, 0, UiForbidden, ref output)
                : CryptUnprotectData(ref input, 0, 0, 0, 0, UiForbidden, ref output);
            if (!ok)
                throw new CryptographicException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            pinned.Free();
            if (output.Data != 0)
            {
                Marshal.Copy(new byte[output.Size], 0, output.Data, output.Size);
                LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public nint Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, nint entropy, nint reserved,
        nint prompt, int flags, ref Blob output);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, nint description, nint entropy, nint reserved,
        nint prompt, int flags, ref Blob output);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}

/// <summary>
/// The copy of the identity key that Windows needs for TLS while the app runs. It has one fixed name per
/// data folder, so a start after a crash replaces exactly the entry that was left behind. Nothing is
/// ever listed or deleted by pattern, and the lasting key is the file, not this entry.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsKeyStore
{
    public static string NameFor(string dataDirectory)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant();
        return "LanMessenger.Tls." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..32];
    }

    public static X509Certificate2 Attach(X509Certificate2 certificate, ECDsa key, string name)
    {
        var blob = PrivateBlob(key);
        try
        {
            var creation = new CngKeyCreationParameters
            {
                Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
                KeyCreationOptions = CngKeyCreationOptions.OverwriteExistingKey,
                ExportPolicy = CngExportPolicies.None
            };
            creation.Parameters.Add(new CngProperty(CngKeyBlobFormat.EccPrivateBlob.Format, blob, CngPropertyOptions.None));
            using var stored = CngKey.Create(CngAlgorithm.ECDsaP256, name, creation);
            using var ecdsa = new ECDsaCng(stored);
            using var withoutKey = X509CertificateLoader.LoadCertificate(certificate.RawData);
            return withoutKey.CopyWithPrivateKey(ecdsa);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(blob);
        }
    }

    public static bool Exists(string name) => CngKey.Exists(name, CngProvider.MicrosoftSoftwareKeyStorageProvider);

    public static void Delete(string name)
    {
        try
        {
            if (Exists(name))
                CngKey.Open(name, CngProvider.MicrosoftSoftwareKeyStorageProvider).Delete();
        }
        catch (CryptographicException) { /* the next start replaces it */ }
    }

    /// <summary>BCRYPT_ECCPRIVATE_BLOB: magic "ECS2", size of a number, then X, Y and D.</summary>
    private static byte[] PrivateBlob(ECDsa key)
    {
        var p = key.ExportParameters(includePrivateParameters: true);
        try
        {
            return [.. "ECS2"u8, 32, 0, 0, 0, .. p.Q.X!, .. p.Q.Y!, .. p.D!];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(p.D);
        }
    }
}

using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RDPVault;

// Windows DPAPI (CurrentUser scope) for small local state that must live outside vault.rdpv while the
// vault is locked (pending certificate pins). The key is derived by Windows from the user's logon
// secret, so the file cannot be read by other accounts or offline from a copied disk. It replaces the
// old AES key that was derived from MachineName/UserDomainName/UserName, which anyone could recompute.
internal static class LocalDataProtection
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RDPVault.PendingCertPins.v2");

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy,
                                                IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
                                                  IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static byte[] Protect(byte[] plaintext)
        => Transform(plaintext, protect: true)
           ?? throw new CryptographicException("Windows could not protect the local data (DPAPI).");

    // Null when the blob is not a DPAPI blob for this user (including files written by older versions).
    public static byte[]? Unprotect(byte[] cipher) => Transform(cipher, protect: false);

    private static byte[]? Transform(byte[] input, bool protect)
    {
        var inHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        var entHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        DATA_BLOB output = default;
        try
        {
            var inBlob = new DATA_BLOB { cbData = input.Length, pbData = inHandle.AddrOfPinnedObject() };
            var entBlob = new DATA_BLOB { cbData = Entropy.Length, pbData = entHandle.AddrOfPinnedObject() };

            bool ok = protect
                ? CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
            if (!ok || output.pbData == IntPtr.Zero) return null;

            byte[] result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            if (output.pbData != IntPtr.Zero)
            {
                for (int i = 0; i < output.cbData; i++) Marshal.WriteByte(output.pbData, i, 0);
                LocalFree(output.pbData);
            }
            inHandle.Free();
            entHandle.Free();
        }
    }

    // One-way digest of a host:port endpoint, so the pending-pin file never names a host even if decrypted.
    public static string EndpointDigest(string endpoint)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.Trim().ToLowerInvariant())));
}

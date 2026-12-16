using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Isopoh.Cryptography.Argon2;

namespace RDPVault;

public sealed class WrongPasswordException : IOException
{
    public WrongPasswordException() : base("Wrong password.") { }
}

public static class VaultCrypto
{
    private static readonly object SaveLock = new();
    private const int MasterKeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int SaltBytes = 32;


    private static byte[] DeriveKey(string secret, byte[] salt, int memKiB, int iterations, int lanes)
    {
        byte[] secretBytes = Encoding.UTF8.GetBytes(secret);
        Argon2? argon2 = null;
        try
        {
            var config = new Argon2Config
            {
                Type = Argon2Type.HybridAddressing,
                Version = Argon2Version.Nineteen,
                MemoryCost = memKiB,
                TimeCost = iterations,
                Lanes = lanes,
                Threads = lanes,
                Password = secretBytes,
                Salt = salt,
                HashLength = MasterKeyBytes
            };
            argon2 = new Argon2(config);
            using var hash = argon2.Hash();
            byte[] key = new byte[MasterKeyBytes];
            Array.Copy(hash.Buffer, key, MasterKeyBytes);
            return key;
        }
        finally
        {
            ((argon2 as object) as IDisposable)?.Dispose();
            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    public static byte[] DerivePasswordKey(string password, VaultFile.KdfParams kdf)
        => DeriveKey(password, Convert.FromBase64String(kdf.Salt), kdf.Mem, kdf.Iter, kdf.Lanes);

    private static byte[] DeriveRecoveryKey(string normalizedCode, string saltB64)
        => DeriveKey(normalizedCode, Convert.FromBase64String(saltB64), 65536, 3, 4);

    public static byte[] DeriveTpmKey(byte[] signature, string saltBase64)
    {
        Argon2? argon2 = null;
        try
        {
            var config = new Argon2Config
            {
                Type = Argon2Type.HybridAddressing,
                Version = Argon2Version.Nineteen,
                MemoryCost = 65536,
                TimeCost = 2,
                Lanes = 4,
                Threads = 4,
                Password = signature,
                Salt = Convert.FromBase64String(saltBase64),
                HashLength = MasterKeyBytes
            };
            argon2 = new Argon2(config);
            using var hash = argon2.Hash();
            byte[] key = new byte[MasterKeyBytes];
            Array.Copy(hash.Buffer, key, MasterKeyBytes);
            return key;
        }
        finally
        {
            ((argon2 as object) as IDisposable)?.Dispose();
        }
    }


    private static (byte[] nonce, byte[] ct) AeadSeal(byte[] key, byte[] plaintext)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        byte[] ct = new byte[plaintext.Length + TagBytes];
        using var gcm = new AesGcm(key, TagBytes);
        gcm.Encrypt(nonce, plaintext, ct.AsSpan(0, plaintext.Length), ct.AsSpan(plaintext.Length));
        return (nonce, ct);
    }

    private static byte[] AeadOpen(byte[] key, byte[] nonce, byte[] ct)
    {
        if (ct.Length < TagBytes) throw new CryptographicException("Blob too short.");
        byte[] pt = new byte[ct.Length - TagBytes];
        using var gcm = new AesGcm(key, TagBytes);
        gcm.Decrypt(nonce, ct.AsSpan(0, ct.Length - TagBytes), ct.AsSpan(ct.Length - TagBytes), pt);
        return pt;
    }

    private static VaultFile.WrappedBlob SealToBlob(byte[] key, byte[] data)
    {
        var (nonce, ct) = AeadSeal(key, data);
        return new VaultFile.WrappedBlob { Nonce = Convert.ToBase64String(nonce), Ct = Convert.ToBase64String(ct) };
    }

    private static byte[] OpenBlob(byte[] key, VaultFile.WrappedBlob blob)
        => AeadOpen(key, Convert.FromBase64String(blob.Nonce), Convert.FromBase64String(blob.Ct));


    public static VaultFile CreateVault(string password, VaultPayload payload, string vaultPath,
                                        out string recoveryCodeDisplay, bool retainRecoveryUntilAcknowledged = false)
    {
        var file = new VaultFile();
        file.Kdf.Salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes));
        file.RecoverySalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes));

        byte[] master = RandomNumberGenerator.GetBytes(MasterKeyBytes);
        byte[]? passwordKey = null;
        byte[]? recoveryKey = null;
        try
        {
            passwordKey = DerivePasswordKey(password, file.Kdf);
            file.Wrap = SealToBlob(passwordKey, master);

            recoveryCodeDisplay = RecoveryCode.Generate();
            recoveryKey = DeriveRecoveryKey(RecoveryCode.Normalize(recoveryCodeDisplay), file.RecoverySalt);
            file.Recovery = SealToBlob(recoveryKey, master);

            file.Data = SealToBlob(master, Serialize(payload));
            if (retainRecoveryUntilAcknowledged)
            {
                payload.PendingRecoveryCode = RecoveryCode.Normalize(recoveryCodeDisplay);
                file.Data = SealToBlob(master, Serialize(payload));
            }
            WriteAtomic(file, vaultPath);
            return file;
        }
        finally
        {
            if (passwordKey != null) CryptographicOperations.ZeroMemory(passwordKey);
            if (recoveryKey != null) CryptographicOperations.ZeroMemory(recoveryKey);
            CryptographicOperations.ZeroMemory(master);
        }
    }

    public static (byte[] Master, VaultPayload Payload) Open(VaultFile file, string password)
    {
        VaultValidation.RequireSupportedVersion(file);
        if (!IsWellFormed(file.Wrap, MasterKeyBytes + TagBytes)) throw new InvalidDataException(DamagedHeaderMessage);
        byte[] passwordKey = DerivePasswordKey(password, file.Kdf);
        byte[]? master = null;
        try
        {
            try { master = OpenBlob(passwordKey, file.Wrap); }
            catch (CryptographicException) { throw new WrongPasswordException(); }

            VaultPayload payload = OpenPayloadOrThrow(file, master);
            byte[] owned = master;
            master = null;
            return (owned, payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordKey);
            if (master != null) CryptographicOperations.ZeroMemory(master);
        }
    }

    public static (byte[] Master, VaultPayload Payload)? OpenWithRecoveryCode(VaultFile file, string typedCode)
    {
        VaultValidation.RequireSupportedVersion(file);
        if (file.Recovery == null || string.IsNullOrEmpty(file.RecoverySalt)) return null;
        if (!IsWellFormed(file.Recovery, MasterKeyBytes + TagBytes)) throw new InvalidDataException(DamagedHeaderMessage);

        string normalized = RecoveryCode.Normalize(typedCode);
        if (normalized.Length < 16) return null;

        byte[] recoveryKey = DeriveRecoveryKey(normalized, file.RecoverySalt);
        byte[]? master = null;
        try
        {
            try { master = OpenBlob(recoveryKey, file.Recovery); }
            catch (CryptographicException) { return null; }

            VaultPayload payload = OpenPayloadOrThrow(file, master);
            byte[] owned = master;
            master = null;
            return (owned, payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recoveryKey);
            if (master != null) CryptographicOperations.ZeroMemory(master);
        }
    }

    public static VaultPayload OpenPayload(VaultFile file, byte[] master) => OpenPayloadOrThrow(file, master);

    private const string DamagedHeaderMessage =
        "This vault file is damaged and could not be opened. Restore the .bak copy next to it.";

    private static bool IsWellFormed(VaultFile.WrappedBlob? blob, int ctBytes)
    {
        if (blob == null) return false;
        try
        {
            return Convert.FromBase64String(blob.Nonce ?? "").Length == NonceBytes &&
                   Convert.FromBase64String(blob.Ct ?? "").Length == ctBytes;
        }
        catch (FormatException) { return false; }
    }

    private static VaultPayload OpenPayloadOrThrow(VaultFile file, byte[] master)
    {
        VaultValidation.RequireSupportedVersion(file);
        byte[] plain;
        try { plain = OpenBlob(master, file.Data); }
        catch (CryptographicException)
        {
            throw new InvalidDataException(
                "This vault file is damaged and could not be decrypted. Restore the .bak copy next to it.");
        }

        try
        {
            return JsonSerializer.Deserialize(plain, VaultJsonContext.Default.VaultPayload) ?? new VaultPayload();
        }
        catch (JsonException)
        {
            throw new InvalidDataException(
                "This vault decrypted but its contents are unreadable. Restore the .bak copy next to it.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }


    public static void Save(VaultFile file, byte[] master, VaultPayload payload, string vaultPath,
                            string? newPassword = null, List<SealEntry>? newSeals = null,
                            bool regenerateRecovery = false, Action<string>? recoveryCodeOut = null,
                            bool retainRecoveryUntilAcknowledged = false)
    {
        lock (SaveLock)
        {
            byte[] key = (byte[])master.Clone();
            try
            {
                if (key.Length != MasterKeyBytes || IsAllZero(key))
                    throw new InvalidOperationException("The vault was locked while saving; nothing was written.");

                SaveCore(file, key, payload, vaultPath, newPassword, newSeals, regenerateRecovery,
                         recoveryCodeOut, retainRecoveryUntilAcknowledged);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private static void SaveCore(VaultFile file, byte[] master, VaultPayload payload, string vaultPath,
                                 string? newPassword, List<SealEntry>? newSeals, bool regenerateRecovery,
                                 Action<string>? recoveryCodeOut, bool retainRecoveryUntilAcknowledged)
    {
        VaultValidation.RequireSupportedVersion(file);
        var before = (file.V, file.Kdf, file.Wrap, file.Recovery, file.RecoverySalt, file.Seals, file.Data,
                      payload.PendingRecoveryCode);
        string? code = null;
        try
        {
            if (newSeals != null) file.Seals = newSeals;

            if (newPassword != null)
            {
                file.Seals = newSeals ?? new List<SealEntry>();
                file.Kdf = new VaultFile.KdfParams
                {
                    Salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes))
                };
                byte[] passwordKey = DerivePasswordKey(newPassword, file.Kdf);
                try { file.Wrap = SealToBlob(passwordKey, master); }
                finally { CryptographicOperations.ZeroMemory(passwordKey); }
            }

            if (regenerateRecovery)
            {
                file.RecoverySalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes));
                code = RecoveryCode.Generate();
                byte[] recoveryKey = DeriveRecoveryKey(RecoveryCode.Normalize(code), file.RecoverySalt);
                try { file.Recovery = SealToBlob(recoveryKey, master); }
                finally { CryptographicOperations.ZeroMemory(recoveryKey); }
                payload.PendingRecoveryCode = retainRecoveryUntilAcknowledged ? RecoveryCode.Normalize(code) : "";
            }

            file.V = 2;
            file.Data = SealToBlob(master, Serialize(payload));
            WriteAtomic(file, vaultPath);
        }
        catch
        {
            (file.V, file.Kdf, file.Wrap, file.Recovery, file.RecoverySalt, file.Seals, file.Data,
             payload.PendingRecoveryCode) = before;
            throw;
        }

        if (code != null) recoveryCodeOut?.Invoke(code);
    }

    private static bool IsAllZero(byte[] data)
    {
        int acc = 0;
        foreach (byte b in data) acc |= b;
        return acc == 0;
    }

    public static void SaveEnvelopeOnly(VaultFile file, string vaultPath) => WriteAtomic(file, vaultPath);

    private static void WriteAtomic(VaultFile file, string vaultPath)
    {
        lock (SaveLock)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(file, VaultJsonContext.Default.VaultFile);
            VaultValidation.RequireSupportedVersion(file);
            if (bytes.Length > VaultValidation.MaxFileBytes)
                throw new IOException("This change would exceed the 16 MB vault limit. Reduce the connection details and try again.");
            var nextHash = SHA256.HashData(bytes);
            WriteBytesAtomic(bytes, vaultPath, keepBackup: true, file.DiskHash);
            file.DiskHash = nextHash;
        }
    }

    public static void WriteBytesAtomic(byte[] bytes, string vaultPath, bool keepBackup)
        => WriteBytesAtomic(bytes, vaultPath, keepBackup, null);

    private static void CheckDiskVersion(string path, byte[] expected)
    {
        using var stream = File.OpenRead(path);
        if (!SHA256.HashData(stream).AsSpan().SequenceEqual(expected))
            throw new IOException("The vault changed on disk. Lock it and unlock it again before saving.");
    }

    public static void ExportBackup(byte[] data, string destination, string vaultPath)
    {
        VaultValidation.Read(data);
        string path = Path.GetFullPath(destination);
        string source = Path.GetFullPath(vaultPath);
        foreach (var suffix in new[] { "", AppPaths.TempSuffix, AppPaths.BackupSuffix, AppPaths.BackupTempSuffix, AppPaths.BeforeRestoreSuffix })
            if (path.Equals(source + suffix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a separate file for your backup.");
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        try
        {
            using (stream)
            {
                stream.Write(data);
                stream.Flush(true);
            }
            try { File.Move(temporary, path, overwrite: true); }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException("Cannot replace this backup. Close it or choose a writable location.", ex);
            }
        }
        catch
        {
            try { File.Delete(temporary); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void WriteBytesAtomic(byte[] bytes, string vaultPath, bool keepBackup, byte[]? expected)
    {
        lock (SaveLock)
        {
            if (expected != null) CheckDiskVersion(vaultPath, expected);
            string? dir = Path.GetDirectoryName(vaultPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = vaultPath + AppPaths.TempSuffix;
            string bak = vaultPath + AppPaths.BackupSuffix;

            const int maxRetries = 3;
            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None,
                                                   bufferSize: 4096, FileOptions.WriteThrough))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(flushToDisk: true);
                    }

                    if (keepBackup && File.Exists(vaultPath))
                    {
                        string bakTmp = vaultPath + AppPaths.BackupTempSuffix;
                        try
                        {
                            CopyDurable(vaultPath, bakTmp);
                            File.Move(bakTmp, bak, overwrite: true);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            try { File.Delete(bakTmp); } catch (Exception) { }
                        }
                    }
                    if (expected != null) CheckDiskVersion(vaultPath, expected);
                    File.Move(tmp, vaultPath, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < maxRetries)
                {
                    System.Threading.Thread.Sleep(50 * attempt);
                }
            }
        }
    }

    private static void CopyDurable(string source, string destination)
    {
        using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var dst = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None,
                                       bufferSize: 4096, FileOptions.WriteThrough);
        src.CopyTo(dst);
        dst.Flush(flushToDisk: true);
    }


    public static string CurrentMachineId()
    {
        byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{Environment.MachineName}|{Environment.UserDomainName}|{Environment.UserName}"));
        return Convert.ToHexString(h, 0, 8);
    }

    public static SealEntry SealTpm(byte[] master, string keyId, byte[] signature, VaultFile file)
    {
        byte[] tpmKey = DeriveTpmKey(signature, file.Kdf.Salt);
        try
        {
            var blob = SealToBlob(tpmKey, master);
            return new SealEntry
            {
                MachineId = CurrentMachineId(),
                KeyId = keyId,
                TpmBlob = $"{blob.Nonce}:{blob.Ct}"
            };
        }
        finally { CryptographicOperations.ZeroMemory(tpmKey); }
    }

    public static byte[]? UnsealTpm(VaultFile file, SealEntry seal, byte[] signature)
    {
        byte[] tpmKey = DeriveTpmKey(signature, file.Kdf.Salt);
        try
        {
            string[] parts = seal.TpmBlob.Split(':');
            if (parts.Length != 2) return null;
            return OpenBlob(tpmKey, new VaultFile.WrappedBlob { Nonce = parts[0], Ct = parts[1] });
        }
        catch { return null; }
        finally { CryptographicOperations.ZeroMemory(tpmKey); }
    }

    private static byte[] Serialize(VaultPayload p)
        => JsonSerializer.SerializeToUtf8Bytes(p, VaultJsonContext.Default.VaultPayload);
}

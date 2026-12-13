using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace RDPVault;

public enum BitLockerStatus { Unknown, Encrypted, NotEncrypted }

public readonly struct FailureOutcome
{
    public bool VaultDestroyed { get; init; }
    public int AttemptsUsed { get; init; }
    public int AttemptsAllowed { get; init; }
    public bool SelfDestructArmed { get; init; }
    public TimeSpan Cooldown { get; init; }
    public bool CounterSaved { get; init; }
}

public static class SecurityEnforcer
{
    private static string LegacyFailsFile => Path.Combine(AppPaths.ExeDir, "rdpvault_fails.json");

    public static void RemoveLegacyState()
    {
        try { if (File.Exists(LegacyFailsFile)) File.Delete(LegacyFailsFile); } catch { }
    }

    public const string CounterNotWritableMessage =
        "RDP Vault cannot write to the vault file, so failed attempts cannot be counted. Unlocking is blocked until the file and its drive are writable again (not read-only, not full, not open in another program).";

    private static readonly ConcurrentDictionary<string, bool> UnrecordedFailures = new(StringComparer.OrdinalIgnoreCase);

    private static long _lastFailureTick = 0;
    private static double _inProcessCooldownSeconds = 0;

    public static TimeSpan CooldownRemaining(VaultFile file)
    {
        if (!file.Policy.ThrottleEnabled) return TimeSpan.Zero;
        int n = file.Fails.Count;
        if (n < 5) return TimeSpan.Zero;

        double seconds = Math.Min(60, Math.Pow(2, Math.Min(n - 4, 6)));

        TimeSpan monotonicLeft = TimeSpan.Zero;
        if (_lastFailureTick > 0 && _inProcessCooldownSeconds > 0)
        {
            double elapsed = Stopwatch.GetElapsedTime(_lastFailureTick).TotalSeconds;
            if (elapsed < _inProcessCooldownSeconds)
                monotonicLeft = TimeSpan.FromSeconds(_inProcessCooldownSeconds - elapsed);
        }

        DateTime readyAt = file.Fails.LastFailUtc.AddSeconds(seconds);
        TimeSpan wallClockLeft = readyAt - DateTime.UtcNow;
        if (wallClockLeft < TimeSpan.Zero) wallClockLeft = TimeSpan.Zero;

        return monotonicLeft > wallClockLeft ? monotonicLeft : wallClockLeft;
    }

    public static FailureOutcome RecordFailure(VaultFile file, string vaultPath)
    {
        var now = DateTime.UtcNow;
        var policy = file.Policy;

        bool clockRolledBack = file.Fails.LastFailUtc != DateTime.MinValue && now < file.Fails.LastFailUtc;

        if (!clockRolledBack && (file.Fails.FirstFailUtc == DateTime.MinValue ||
            (now - file.Fails.FirstFailUtc).TotalMinutes > policy.WindowMinutes))
        {
            if (_lastFailureTick == 0 || Stopwatch.GetElapsedTime(_lastFailureTick).TotalMinutes > policy.WindowMinutes)
            {
                file.Fails.Count = 1;
                file.Fails.FirstFailUtc = now;
            }
            else
            {
                file.Fails.Count++;
            }
        }
        else
        {
            file.Fails.Count++;
        }

        file.Fails.LastFailUtc = clockRolledBack ? file.Fails.LastFailUtc.AddSeconds(1) : now;

        _lastFailureTick = Stopwatch.GetTimestamp();
        _inProcessCooldownSeconds = file.Fails.Count < 5 ? 0 : Math.Min(60, Math.Pow(2, Math.Min(file.Fails.Count - 4, 6)));

        bool destroy = policy.SelfDestructEnabled && file.Fails.Count >= policy.MaxAttempts;

        bool saved = true;
        if (destroy)
        {
            ShredVault(vaultPath);
        }
        else
        {
            try
            {
                VaultCrypto.SaveEnvelopeOnly(file, vaultPath);
                UnrecordedFailures.TryRemove(Key(vaultPath), out _);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                saved = false;
                UnrecordedFailures[Key(vaultPath)] = true;
            }
        }

        return new FailureOutcome
        {
            VaultDestroyed = destroy,
            AttemptsUsed = file.Fails.Count,
            AttemptsAllowed = policy.MaxAttempts,
            SelfDestructArmed = policy.SelfDestructEnabled,
            Cooldown = CooldownRemaining(file),
            CounterSaved = saved
        };
    }

    public static void ClearFailures(VaultFile file, string vaultPath)
    {
        _lastFailureTick = 0;
        _inProcessCooldownSeconds = 0;
        if (file.Fails.Count == 0 && file.Fails.FirstFailUtc == DateTime.MinValue) return;
        file.Fails = new FailState();
        try
        {
            VaultCrypto.SaveEnvelopeOnly(file, vaultPath);
            UnrecordedFailures.TryRemove(Key(vaultPath), out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static string? AttemptBlockedReason(VaultFile file, string vaultPath)
    {
        if (!file.Policy.ThrottleEnabled && !file.Policy.SelfDestructEnabled) return null;
        if (UnrecordedFailures.ContainsKey(Key(vaultPath))) return CounterNotWritableMessage;
        return CanWriteCounter(vaultPath) ? null : CounterNotWritableMessage;
    }

    public static bool CanWriteCounter(string vaultPath)
    {
        try
        {
            if (!File.Exists(vaultPath)) return false;
            if ((File.GetAttributes(vaultPath) & FileAttributes.ReadOnly) != 0) return false;
            using (new FileStream(vaultPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) { }
            string probe = vaultPath + AppPaths.TempSuffix;
            bool existed = File.Exists(probe);
            using (new FileStream(probe, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
            if (!existed) File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static string Key(string vaultPath)
    {
        try { return Path.GetFullPath(vaultPath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return vaultPath; }
    }

    public static void ShredVault(string vaultPath)
    {
        string? dir = Path.GetDirectoryName(vaultPath);
        string pendingCerts = string.IsNullOrEmpty(dir) ? "" : Path.Combine(dir, "pending_certs.dat");
        foreach (string path in new[] { vaultPath,
                                        vaultPath + AppPaths.BackupSuffix,
                                        vaultPath + AppPaths.TempSuffix,
                                        vaultPath + AppPaths.BackupTempSuffix,
                                        vaultPath + AppPaths.BeforeRestoreSuffix,
                                        pendingCerts })
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                long len = new FileInfo(path).Length;
                if (len > 0)
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
                    byte[] noise = RandomNumberGenerator.GetBytes((int)Math.Min(len, 1 << 20));
                    long written = 0;
                    while (written < len)
                    {
                        int chunk = (int)Math.Min(noise.Length, len - written);
                        fs.Write(noise, 0, chunk);
                        written += chunk;
                    }
                    fs.Flush(true);
                }
                File.Delete(path);
            }
            catch { }
        }
    }

    public static BitLockerStatus CheckDrive(string driveLetter)
    {
        if (!OperatingSystem.IsWindows()) return BitLockerStatus.Unknown;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "manage-bde",
                Arguments = $"-status {driveLetter}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return BitLockerStatus.Unknown;

            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) { try { p.Kill(true); } catch { } return BitLockerStatus.Unknown; }

            if (output.Contains("Protection On", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("Percentage Encrypted: 100", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("Fully Encrypted", StringComparison.OrdinalIgnoreCase))
                return BitLockerStatus.Encrypted;

            if (output.Contains("Protection Off", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("Fully Decrypted", StringComparison.OrdinalIgnoreCase))
                return BitLockerStatus.NotEncrypted;

            return BitLockerStatus.Unknown;
        }
        catch { return BitLockerStatus.Unknown; }
    }
}

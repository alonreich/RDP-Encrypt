using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace RDPVault;

public static class InstallerService
{
    public static string InstallDir => AppPaths.InstallDir;
    public static string InstalledExe => AppPaths.InstalledExe;

    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RDPVault";
    private const string ProgId = "RDPVault.Link";
    private const string LegacyExt = ".rdpvlink";

    public static bool IsInstalledLocation()
    {
        string currentExe = Environment.ProcessPath ?? "";
        return !string.IsNullOrEmpty(currentExe) &&
               currentExe.Equals(InstalledExe, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static List<Process> OwnSessionInstances(bool excludeCurrent)
    {
        int currentPid = Environment.ProcessId;
        int session;
        try { session = Process.GetCurrentProcess().SessionId; } catch { session = -1; }
        var mine = new List<Process>();
        Process[] all;
        try { all = Process.GetProcessesByName("RDPVault"); }
        catch { return mine; }
        foreach (var p in all)
        {
            bool keep;
            try { keep = (!excludeCurrent || p.Id != currentPid) && (session < 0 || p.SessionId == session); }
            catch { keep = false; }
            if (keep) mine.Add(p);
            else { try { p.Dispose(); } catch { } }
        }
        return mine;
    }

    public static int RunningInstanceCount(bool excludeCurrent = true)
    {
        var list = OwnSessionInstances(excludeCurrent);
        foreach (var p in list) { try { p.Dispose(); } catch { } }
        return list.Count;
    }

    public static bool WaitForOtherInstancesToExit(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (RunningInstanceCount(excludeCurrent: true) == 0) return true;
            Thread.Sleep(200);
        }
        return RunningInstanceCount(excludeCurrent: true) == 0;
    }

    public static AppVersion? InstalledVersion()
    {
        try
        {
            if (!File.Exists(InstalledExe)) return null;
            var info = FileVersionInfo.GetVersionInfo(InstalledExe);
            return new AppVersion(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch
        {
            return null;
        }
    }

    public static void KillRunningInstances(bool excludeCurrent = true, Action<string>? log = null)
    {
        int currentPid = Environment.ProcessId;
        var targets = OwnSessionInstances(excludeCurrent);
        if (targets.Count == 0) return;

        bool needTaskKillFallback = false;
        int session = -1;
        try { session = Process.GetCurrentProcess().SessionId; } catch { }

        foreach (var p in targets)
        {
            try
            {
                log?.Invoke($"Closing running copy (PID {p.Id})...");
                p.Kill(entireProcessTree: true);
            }
            catch
            {
                needTaskKillFallback = true;
            }
            finally
            {
                try { p.Dispose(); } catch { }
            }
        }

        if (needTaskKillFallback && session >= 0)
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "taskkill.exe",
                    Arguments = $"/F /FI \"PID ne {currentPid}\" /FI \"SESSION eq {session}\" /IM RDPVault.exe /T",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                proc?.WaitForExit(1000);
            }
            catch { }
        }

        for (int i = 0; i < 16; i++)
        {
            if (RunningInstanceCount(excludeCurrent) == 0) break;
            Thread.Sleep(25);
        }
    }

    public static void InstallWithProgress(Action<string> log)
    {
        string currentExe = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(currentExe))
            throw new InstallFailedException("Could not resolve the current executable path.", previousVersionIntact: true);

        bool swapped = false;
        try
        {
            log($"Creating installation directory: {InstallDir}");
            Directory.CreateDirectory(InstallDir);

            log("Checking for running copies and releasing process locks...");
            KillRunningInstances(excludeCurrent: true, log);

            if (!currentExe.Equals(InstalledExe, StringComparison.OrdinalIgnoreCase))
            {
                ReplaceInstalledExe(currentExe, log);
                swapped = true;
            }

            log("Registering the uninstaller with Programs and Features...");
            WriteUninstallEntry(AppVersion.Current.ToString());

            log("Registering the .rdpvlink file type...");
            try { RegisterFileAssociation(InstalledExe); }
            catch (Exception ex) { log($"  (skipped: {ex.Message})"); }

            log("Creating the Desktop shortcut...");
            TryShortcut(log, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "RDP Vault.lnk"));

            log("Creating the Start Menu shortcut...");
            string startMenuDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), "RDP Vault");
            Directory.CreateDirectory(startMenuDir);
            TryShortcut(log, Path.Combine(startMenuDir, "RDP Vault.lnk"));

            log("Verifying the installation...");
            if (!File.Exists(InstalledExe)) throw new Exception("Post-install check failed: the executable is missing.");
            var installed = InstalledVersion();
            if (installed != null && installed.Value != AppVersion.Current)
                throw new Exception($"Post-install check failed: the installed copy reports version {installed.Value}, expected {AppVersion.Current}.");
            log($"Done. RDP Vault {AppVersion.Current} is installed.");
        }
        catch (InstallFailedException)
        {
            throw;
        }
        catch (Exception ex) when (swapped)
        {
            log("Installation failed after the program file was replaced. Putting the previous version back...");
            bool restored = RollBackToPreviousVersion(log);
            throw new InstallFailedException(ex.Message, restored);
        }
        catch (Exception ex)
        {
            throw new InstallFailedException(ex.Message, previousVersionIntact: true);
        }
    }

    private static void WriteUninstallEntry(string displayVersion)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
        key.SetValue("DisplayName", "RDP Vault (Encrypted Connection Manager)");
        key.SetValue("DisplayIcon", InstalledExe);
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{InstalledExe}\" --uninstall --quiet");
        key.SetValue("DisplayVersion", displayVersion);
        key.SetValue("Publisher", "RDPVault Open Source");
        key.SetValue("EstimatedSize", new FileInfo(InstalledExe).Length / 1024, RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public static bool HasPendingRollback => File.Exists(InstalledExe + OldSuffix);

    public static void ConfirmHealthyStart()
    {
        try { File.Delete(InstalledExe + OldSuffix); } catch { }
    }

    public static bool RollBackToPreviousVersion(Action<string> log)
    {
        string backup = InstalledExe + OldSuffix;
        if (!File.Exists(backup))
        {
            log("No previous version is available to put back.");
            return false;
        }
        for (int attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                File.Move(backup, InstalledExe, overwrite: true);
                try { File.Delete(InstalledExe + NewSuffix); } catch { }
                var restored = InstalledVersion();
                try { WriteUninstallEntry(restored?.ToString() ?? ""); } catch { }
                log($"Restored the previous version{(restored is { } v ? " " + v : "")}.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    log($"Could not put the previous version back: {ex.Message} It is kept as {backup}.");
                    return false;
                }
                Thread.Sleep(300);
            }
        }
        return false;
    }

    public enum LaunchOutcome
    {
        Started,
        RolledBack,
        Failed
    }

    public static LaunchOutcome LaunchInstalledAndVerify(Action<string> log, TimeSpan timeout)
    {
        bool pending = HasPendingRollback;
        Process? process = null;
        try
        {
            process = Process.Start(new ProcessStartInfo { FileName = InstalledExe, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            log($"The new version could not be started: {ex.Message}");
        }

        try
        {
            if (!pending) return process != null ? LaunchOutcome.Started : LaunchOutcome.Failed;

            if (process != null)
            {
                var deadline = DateTime.UtcNow + timeout;
                while (DateTime.UtcNow < deadline)
                {
                    if (!HasPendingRollback) return LaunchOutcome.Started;
                    if (process.HasExited) break;
                    Thread.Sleep(250);
                }
                if (!HasPendingRollback) return LaunchOutcome.Started;
                if (!process.HasExited) return LaunchOutcome.Started;
                log($"The new version closed right after starting (exit code {process.ExitCode}).");
            }

            if (!RollBackToPreviousVersion(log)) return LaunchOutcome.Failed;
            try
            {
                using var old = Process.Start(new ProcessStartInfo { FileName = InstalledExe, UseShellExecute = false });
            }
            catch (Exception ex)
            {
                log($"The previous version could not be started: {ex.Message}");
            }
            return LaunchOutcome.RolledBack;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private const string NewSuffix = ".new";
    private const string OldSuffix = ".old";

    private static void ReplaceInstalledExe(string sourceExe, Action<string> log)
    {
        string staged = InstalledExe + NewSuffix;
        string backup = InstalledExe + OldSuffix;

        log($"Copying the new version to: {staged}");
        try { File.Delete(staged); } catch { }
        File.Copy(sourceExe, staged, overwrite: true);

        log("Checking the copied file...");
        if (!HashesMatch(sourceExe, staged))
        {
            try { File.Delete(staged); } catch { }
            throw new InstallFailedException("The copied program file does not match the original (disk or antivirus interference).", previousVersionIntact: true);
        }

        const int maxRetries = 5;
        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                if (File.Exists(InstalledExe))
                {
                    log("Swapping in the new version (the previous one is kept until the install finishes)...");
                    File.Replace(staged, InstalledExe, backup, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(staged, InstalledExe);
                }
                return;
            }
            catch (IOException ex) when (attempt < maxRetries)
            {
                log($"The program file is still in use, retrying ({attempt}/{maxRetries}): {ex.Message}");
                Thread.Sleep(300 * attempt);
            }
            catch (UnauthorizedAccessException ex) when (attempt < maxRetries)
            {
                log($"Access to the program file was refused, retrying ({attempt}/{maxRetries}): {ex.Message}");
                Thread.Sleep(300 * attempt);
            }
            catch (Exception ex)
            {
                RestoreAfterFailedSwap(staged, backup, log);
                bool intact = File.Exists(InstalledExe) || !File.Exists(backup);
                throw new InstallFailedException($"Could not replace {InstalledExe}: {ex.Message}", intact);
            }
        }
    }

    private static void RestoreAfterFailedSwap(string staged, string backup, Action<string> log)
    {
        try { File.Delete(staged); } catch { }
        try
        {
            if (!File.Exists(InstalledExe) && File.Exists(backup))
            {
                File.Move(backup, InstalledExe);
                log("Restored the previous version.");
            }
        }
        catch { }
    }

    private static bool HashesMatch(string a, string b)
    {
        using var fa = File.OpenRead(a);
        using var fb = File.OpenRead(b);
        if (fa.Length != fb.Length) return false;
        byte[] ha = System.Security.Cryptography.SHA256.HashData(fa);
        byte[] hb = System.Security.Cryptography.SHA256.HashData(fb);
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(ha, hb);
    }

    private static void TryShortcut(Action<string> log, string path)
    {
        try
        {
            ShellLink.Create(path, InstalledExe, "", "Encrypted RDP Connection Manager", InstalledExe);
        }
        catch (Exception ex)
        {
            log($"  WARNING: could not create {Path.GetFileName(path)} - {ex.Message}");
        }
    }

    private static void RegisterFileAssociation(string exePath)
    {
        using (var ext = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{LegacyExt}"))
            ext.SetValue("", ProgId);

        using (var progId = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progId.SetValue("", "RDP Vault Connection");
            using (var icon = progId.CreateSubKey("DefaultIcon"))
                icon.SetValue("", $"\"{exePath}\",0");
            using (var cmd = progId.CreateSubKey(@"shell\open\command"))
                cmd.SetValue("", $"\"{exePath}\" --launch \"%1\"");
        }
    }

    private static void UnregisterFileAssociation()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgId}", false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{LegacyExt}", false); } catch { }
    }

    public static void LaunchInstalledAndExit()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = InstalledExe, UseShellExecute = false });
        }
        catch { }
        Environment.Exit(0);
    }


    public static bool InstalledVaultExists() => File.Exists(AppPaths.InstalledVaultPath);

    public static string? UninstallWithProgress(Action<string> log, bool keepVault)
    {
        string? rescuedTo = null;
        try
        {
            log("Checking for running copies and releasing process locks...");
            KillRunningInstances(excludeCurrent: true, log);

            if (keepVault && InstalledVaultExists())
            {
                log("Rescuing your vault before removing the program...");
                rescuedTo = RescueVault();
                log($"  Your vault has been copied to: {rescuedTo}");
                log("  Keep this file. It still needs your master password or Recovery Code.");
            }
            else if (!keepVault && InstalledVaultExists())
            {
                log("Securely erasing the vault at your request...");
                SecurityEnforcer.ShredVault(AppPaths.InstalledVaultPath);
            }

            log("Removing the Programs and Features entry...");
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false); } catch { }

            log("Removing the .rdpvlink file type...");
            UnregisterFileAssociation();

            log("Removing shortcuts...");
            string desktopShortcut = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "RDP Vault.lnk");
            try { if (File.Exists(desktopShortcut)) File.Delete(desktopShortcut); } catch { }

            string startMenuDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), "RDP Vault");
            try { if (Directory.Exists(startMenuDir)) Directory.Delete(startMenuDir, true); } catch { }

            log("Removing program files...");
            bool isInstalledExe = IsInstalledLocation();
            if (isInstalledExe)
            {
                string batchPath = Path.Combine(Path.GetTempPath(), $"rdpvault_uninstall_{Environment.ProcessId}.cmd");
                string batchContent =
                    "@echo off\r\n" +
                    "set /a count=0\r\n" +
                    ":wait_loop\r\n" +
                    "ping 127.0.0.1 -n 2 >nul\r\n" +
                    "set /a count+=1\r\n" +
                    $"del /f /q \"{InstalledExe}\" >nul 2>&1\r\n" +
                    $"if exist \"{InstalledExe}\" (\r\n" +
                    "    if %count% lss 300 goto wait_loop\r\n" +
                    ")\r\n" +
                    $"rmdir /s /q \"{InstallDir}\" >nul 2>&1\r\n" +
                    "(goto) 2>nul & del /f /q \"%~f0\"\r\n";
                File.WriteAllText(batchPath, batchContent);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/C \"{batchPath}\"",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            else
            {
                try { if (File.Exists(InstalledExe)) File.Delete(InstalledExe); } catch { }
                try { if (Directory.Exists(InstallDir)) Directory.Delete(InstallDir, true); } catch { }
            }

            log("RDP Vault has been uninstalled.");
            return rescuedTo;
        }
        catch (Exception ex)
        {
            log($"ERROR: {ex.Message}");
            return rescuedTo;
        }
    }

    private static string RescueVault()
    {
        Directory.CreateDirectory(AppPaths.RescueDir);
        string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
        string ext = Path.GetExtension(AppPaths.VaultFileName);
        string dest = Path.Combine(AppPaths.RescueDir, $"vault-{stamp}{ext}");
        int suffix = 1;
        while (File.Exists(dest))
        {
            dest = Path.Combine(AppPaths.RescueDir, $"vault-{stamp}-{suffix}{ext}");
            suffix++;
        }
        File.Copy(AppPaths.InstalledVaultPath, dest, overwrite: false);

        string bak = AppPaths.InstalledVaultPath + AppPaths.BackupSuffix;
        if (File.Exists(bak))
        {
            try { File.Copy(bak, dest + AppPaths.BackupSuffix, overwrite: false); } catch { }
        }
        return dest;
    }
}

public sealed class InstallFailedException : Exception
{
    public InstallFailedException(string message, bool previousVersionIntact) : base(message)
    {
        PreviousVersionIntact = previousVersionIntact;
    }

    public bool PreviousVersionIntact { get; }
}

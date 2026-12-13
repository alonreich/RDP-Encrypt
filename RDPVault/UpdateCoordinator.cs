using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace RDPVault;

public enum UpdateStage
{
    Idle,
    Checking,
    Available,
    Downloading,
    ReadyToInstall,
    Failed
}

public static class UpdateCoordinator
{
    private static CancellationTokenSource? _cts;
    private static DateTime _lastAutomaticCheckUtc = DateTime.MinValue;
    private static string? _dismissedVersion;

    public static UpdateStage Stage { get; private set; } = UpdateStage.Idle;
    public static ReleaseInfo? Release { get; private set; }
    public static string Message { get; private set; } = "";
    public static string? DownloadedFile { get; private set; }
    public static string? DownloadedSha256 { get; private set; }
    public static DownloadProgress? Progress { get; private set; }
    public static DateTime? LastCheckedLocal { get; private set; }

    public static event Action? Changed;

    public static string DownloadDir => Path.Combine(Path.GetTempPath(), "RDPVault-update");

    public static bool CanInstallInPlace => AppPaths.IsInstalledRuntime;

    public static bool BannerVisible =>
        Stage == UpdateStage.Downloading ||
        (Stage is UpdateStage.Available or UpdateStage.ReadyToInstall && Release != null &&
         !string.Equals(_dismissedVersion, Release.Version.ToString(), StringComparison.Ordinal) &&
         (Stage == UpdateStage.ReadyToInstall ||
          !string.Equals(SessionManager.Current.Payload?.Settings.SkippedUpdateVersion, Release.Version.ToString(), StringComparison.Ordinal)));

    private static void Set(UpdateStage stage, string message)
    {
        Stage = stage;
        Message = message;
        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    public static void MaybeCheckAutomatically()
    {
        var settings = SessionManager.Current.Payload?.Settings;
        if (settings == null || !settings.CheckForUpdatesAutomatically) return;
        if (Stage is UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.ReadyToInstall) return;
        if (!UpdateChecker.IsDue(_lastAutomaticCheckUtc, DateTime.UtcNow)) return;
        _lastAutomaticCheckUtc = DateTime.UtcNow;
        _ = CheckAsync(manual: false);
    }

    public static async Task<UpdateCheckResult?> CheckAsync(bool manual)
    {
        if (Stage is UpdateStage.Checking or UpdateStage.Downloading) return null;
        if (Stage == UpdateStage.ReadyToInstall && Release != null)
        {
            if (manual)
            {
                _dismissedVersion = null;
                Dispatcher.UIThread.Post(() => Changed?.Invoke());
            }
            return new UpdateCheckResult(UpdateCheckOutcome.UpdateAvailable, Release, $"Version {Release.Version} is downloaded and ready to install.");
        }

        Set(UpdateStage.Checking, "Checking for updates...");
        var result = await UpdateChecker.CheckAsync(UpdateChecker.WindowsAssetName, CancellationToken.None).ConfigureAwait(false);
        LastCheckedLocal = DateTime.Now;
        if (manual) _dismissedVersion = null;

        switch (result.Outcome)
        {
            case UpdateCheckOutcome.UpdateAvailable:
                Release = result.Release;
                if (manual && Release != null) await Dispatcher.UIThread.InvokeAsync(() => ForgetSkipAsync(Release.Version));
                Set(UpdateStage.Available, result.Message);
                break;
            case UpdateCheckOutcome.UpToDate:
                Release = null;
                Set(UpdateStage.Idle, result.Message);
                break;
            default:
                _lastAutomaticCheckUtc = DateTime.UtcNow - UpdateChecker.AutomaticInterval + TimeSpan.FromHours(1);
                if (Release != null && Release.Version > AppVersion.Current)
                    Set(UpdateStage.Available,
                        $"{result.Message} Version {Release.Version}, found earlier, is still available.");
                else
                    Set(manual ? UpdateStage.Failed : UpdateStage.Idle, result.Message);
                break;
        }
        return result;
    }

    public static void Dismiss()
    {
        if (Release != null) _dismissedVersion = Release.Version.ToString();
        if (Stage == UpdateStage.Downloading) CancelDownload();
        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    public static async Task SkipAsync()
    {
        var settings = SessionManager.Current.Payload?.Settings;
        if (settings == null || Release == null) return;
        string previous = settings.SkippedUpdateVersion;
        string skipped = Release.Version.ToString();
        await SessionManager.Current.SaveAsync(() => settings.SkippedUpdateVersion = skipped,
                                               () => settings.SkippedUpdateVersion = previous);
        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    private static async Task ForgetSkipAsync(AppVersion version)
    {
        var settings = SessionManager.Current.Payload?.Settings;
        if (settings == null || !string.Equals(settings.SkippedUpdateVersion, version.ToString(), StringComparison.Ordinal)) return;
        await SessionManager.Current.SaveAsync(() => settings.SkippedUpdateVersion = "",
                                               () => settings.SkippedUpdateVersion = version.ToString());
    }

    public static async Task DownloadAsync()
    {
        if (Release == null || Stage is UpdateStage.Downloading or UpdateStage.ReadyToInstall) return;
        var release = Release;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        Progress = new DownloadProgress(0, release.FindAsset(UpdateChecker.WindowsAssetName)?.Size ?? 0, false);
        Set(UpdateStage.Downloading, $"Downloading RDP Vault {release.Version}...");

        var reporter = new Progress<DownloadProgress>(p =>
        {
            Progress = p;
            Changed?.Invoke();
        });

        try
        {
            var download = await UpdateChecker.DownloadVerifiedAsync(release, UpdateChecker.WindowsAssetName, DownloadDir,
                                                                     reporter, _cts.Token).ConfigureAwait(false);
            DownloadedFile = download.Path;
            DownloadedSha256 = download.Sha256;
            Set(UpdateStage.ReadyToInstall, $"RDP Vault {release.Version} is downloaded and its publisher signature is verified.");
        }
        catch (OperationCanceledException)
        {
            Set(UpdateStage.Available, "Download paused. It continues where it stopped when you try again.");
        }
        catch (Exception ex)
        {
            Set(UpdateStage.Available, "Download failed: " + ex.Message);
        }
    }

    public static void CancelDownload()
    {
        try { _cts?.Cancel(); } catch { }
    }

    public static async Task<string?> LaunchInstallerAsync()
    {
        string? file = DownloadedFile;
        string? expected = DownloadedSha256;
        if (file == null || expected == null || !File.Exists(file))
        {
            DownloadedFile = null;
            Set(UpdateStage.Available, "The downloaded update is missing. Download it again.");
            return "The downloaded update is missing. Download it again.";
        }
        try
        {
            string actual = await UpdateChecker.HashFileAsync(file, CancellationToken.None).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                try { File.Delete(file); } catch { }
                DownloadedFile = null;
                Set(UpdateStage.Available, "The downloaded update changed on disk and was deleted. Download it again.");
                return "The downloaded update changed on disk after it was verified, so it was deleted and not started. Download it again.";
            }

            var psi = new ProcessStartInfo { FileName = file, UseShellExecute = false };
            psi.ArgumentList.Add("--upgrade");
            psi.ArgumentList.Add("--relaunch");
            using var process = Process.Start(psi);
            if (process == null) return "Windows did not start the update.";
            bool exited = await Task.Run(() => process.WaitForExit(2000)).ConfigureAwait(false);
            if (exited)
                return $"The update closed immediately (exit code {process.ExitCode}). Nothing was changed; RDP Vault stays open.";
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public static void OpenReleasePage()
    {
        string url = Release?.PageUrl ?? UpdateChecker.ReleasesPage;
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
    }

    public static void CleanupFinishedDownloads()
    {
        try
        {
            if (!Directory.Exists(DownloadDir)) return;
            foreach (string f in Directory.GetFiles(DownloadDir, "RDPVault-*"))
            {
                string name = Path.GetFileName(f);
                string core = name.Replace(".partial", "", StringComparison.OrdinalIgnoreCase);
                core = Path.GetFileNameWithoutExtension(core)["RDPVault-".Length..];
                if (AppVersion.TryParse(core, out var v) && v > AppVersion.Current) continue;
                try { File.Delete(f); } catch { }
            }
            if (Directory.GetFileSystemEntries(DownloadDir).Length == 0) Directory.Delete(DownloadDir);
        }
        catch { }
    }
}

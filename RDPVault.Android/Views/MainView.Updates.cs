using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using RDPVault;
using RDPVault.Android.Platform;

namespace RDPVault.Android.Views;

public partial class MainView
{
    private const string ApkMimeType = "application/vnd.android.package-archive";

    private ReleaseInfo? _availableRelease;
    private bool _updateCheckRunning;
    private bool _updateBannerDismissed;
    private bool _whatsNewChecked;
    private CancellationTokenSource? _updateDownloadCts;
    private string? _verifiedApkPath;
    private AppVersion? _verifiedApkVersion;
    private bool _updateOverlayShowsRelease;

    private bool UpdateDownloading => _updateDownloadCts != null;

    private bool IsVerifiedApkReady =>
        _availableRelease != null && _verifiedApkPath != null &&
        _verifiedApkVersion == _availableRelease.Version && File.Exists(_verifiedApkPath);

    private string UpdateCacheDir =>
        Path.Combine(AndroidContext.CacheDir?.AbsolutePath ?? Path.GetTempPath(), "update");

    private void InitializeUpdates()
    {
        BtnBannerUpdateDetails.Click += (_, _) => ShowUpdateOverlay();
        BtnBannerUpdateDismiss.Click += (_, _) =>
        {
            _updateBannerDismissed = true;
            RefreshUpdateBanner();
        };
        BtnUpdateOverlayClose.Click += (_, _) =>
        {
            if (UpdateDownloading && _updateOverlayShowsRelease)
            {
                try { _updateDownloadCts?.Cancel(); } catch { }
                return;
            }
            OverlayUpdate.IsVisible = false;
        };
        BtnUpdateOverlayBackup.Click += async (_, _) =>
        {
            if (UpdateDownloading) return;
            OverlayUpdate.IsVisible = false;
            await ShareVaultBackupAsync();
        };
        BtnUpdateOverlaySkip.Click += (_, _) =>
        {
            if (UpdateDownloading) return;
            if (_availableRelease != null)
                AppPrefs.SetString(AppPrefs.KeySkippedUpdateVersion, _availableRelease.Version.ToString());
            OverlayUpdate.IsVisible = false;
            RefreshUpdateBanner();
            ShowToast("You will not be reminded about this version again.");
        };
        BtnUpdateOverlayDownload.Click += async (_, _) => await DownloadAndInstallUpdateAsync();

        ChkSettingsAutoUpdate.IsCheckedChanged += (_, _) =>
        {
            if (_suppressSettingsSave) return;
            AppPrefs.SetBool(AppPrefs.KeyAutoUpdateCheck, ChkSettingsAutoUpdate.IsChecked == true);
        };
        BtnSettingsCheckUpdates.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);
        BtnSettingsWhatsNew.Click += (_, _) => ShowWhatsNewOverlay(AppVersion.Current, ReleaseNotes.ForBundledVersion(AppVersion.Current));

        CleanupUpdateDownloads();
    }

    private void CleanupUpdateDownloads()
    {
        try
        {
            string dir = UpdateCacheDir;
            if (!Directory.Exists(dir)) return;
            foreach (string f in Directory.GetFiles(dir, "RDPVault-*"))
            {
                string core = Path.GetFileName(f).Replace(".partial", "", StringComparison.OrdinalIgnoreCase);
                core = Path.GetFileNameWithoutExtension(core)["RDPVault-".Length..];
                if (AppVersion.TryParse(core, out var v) && v > AppVersion.Current) continue;
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    private void PopulateUpdateSettings()
    {
        ChkSettingsAutoUpdate.IsChecked = AppPrefs.GetBool(AppPrefs.KeyAutoUpdateCheck, true);
        string commit = string.IsNullOrEmpty(AppVersion.CurrentCommit) ? "" : $" (build {AppVersion.CurrentCommit})";
        TxtSettingsAppVersion.Text = $"You have RDP Vault {AppVersion.Current}{commit}.";
        long ticks = AppPrefs.GetLong(AppPrefs.KeyLastUpdateCheckUtcTicks);
        if (_availableRelease != null)
            SetUpdateStatus($"Version {_availableRelease.Version} is available.", false);
        else if (ticks > 0)
            SetUpdateStatus($"Last checked {new DateTime(ticks, DateTimeKind.Utc).ToLocalTime():g}.", false);
        else
            TxtSettingsUpdateStatus.IsVisible = false;
    }

    private void SetUpdateStatus(string text, bool error)
    {
        TxtSettingsUpdateStatus.Text = text;
        TxtSettingsUpdateStatus.Foreground = new Avalonia.Media.SolidColorBrush(
            Avalonia.Media.Color.Parse(error ? "#FF6B6B" : "#8A8A93"));
        TxtSettingsUpdateStatus.IsVisible = true;
    }

    private void OnUnlockedSurfaceShownForUpdates()
    {
        RefreshUpdateBanner();
        if (!PanelUnlocked.IsVisible || _payload == null) return;

        if (!_whatsNewChecked)
        {
            _whatsNewChecked = true;
            string current = AppVersion.Current.ToString();
            string lastSeen = AppPrefs.GetString(AppPrefs.KeyLastSeenVersion, "");
            if (!string.Equals(lastSeen, current, StringComparison.Ordinal))
            {
                AppPrefs.SetString(AppPrefs.KeyLastSeenVersion, current);
                if ((_payload.Profiles?.Count ?? 0) > 0)
                {
                    ShowWhatsNewOverlay(AppVersion.Current, ReleaseNotes.ForBundledUpgrade(lastSeen, AppVersion.Current));
                    return;
                }
            }
        }

        if (!AppPrefs.GetBool(AppPrefs.KeyAutoUpdateCheck, true)) return;
        long last = AppPrefs.GetLong(AppPrefs.KeyLastUpdateCheckUtcTicks);
        var lastUtc = last > 0 ? new DateTime(last, DateTimeKind.Utc) : DateTime.MinValue;
        if (!UpdateChecker.IsDue(lastUtc, DateTime.UtcNow)) return;
        _ = CheckForUpdatesAsync(manual: false);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateCheckRunning || UpdateDownloading) return;
        _updateCheckRunning = true;
        if (manual)
        {
            BtnSettingsCheckUpdates.IsEnabled = false;
            SetUpdateStatus("Checking for updates...", false);
        }
        try
        {
            var result = await Task.Run(() => UpdateChecker.CheckAsync(UpdateChecker.AndroidAssetName, CancellationToken.None));
            var checkedAt = result.Outcome == UpdateCheckOutcome.Failed
                ? DateTime.UtcNow - UpdateChecker.AutomaticInterval + TimeSpan.FromHours(1)
                : DateTime.UtcNow;
            AppPrefs.SetLong(AppPrefs.KeyLastUpdateCheckUtcTicks, checkedAt.Ticks);

            if (result.Outcome == UpdateCheckOutcome.UpdateAvailable && result.Release != null)
            {
                _availableRelease = result.Release;
                if (manual)
                {
                    AppPrefs.SetString(AppPrefs.KeySkippedUpdateVersion, "");
                    _updateBannerDismissed = false;
                }
            }
            else if (result.Outcome == UpdateCheckOutcome.UpToDate)
            {
                _availableRelease = null;
            }

            if (manual)
            {
                SetUpdateStatus(result.Message, result.Outcome == UpdateCheckOutcome.Failed);
                if (result.Outcome == UpdateCheckOutcome.UpdateAvailable) ShowUpdateOverlay();
            }
            RefreshUpdateBanner();
        }
        finally
        {
            _updateCheckRunning = false;
            BtnSettingsCheckUpdates.IsEnabled = true;
        }
    }

    private void RefreshUpdateBanner()
    {
        var r = _availableRelease;
        bool skipped = r != null &&
                       string.Equals(AppPrefs.GetString(AppPrefs.KeySkippedUpdateVersion, ""), r.Version.ToString(), StringComparison.Ordinal);
        bool show = r != null && (UpdateDownloading || (!skipped && !_updateBannerDismissed)) && PanelUnlocked.IsVisible;
        BannerUpdate.IsVisible = show;
        if (show)
            TxtBannerUpdate.Text = UpdateDownloading
                ? $"Downloading RDP Vault {r!.Version}..."
                : IsVerifiedApkReady
                    ? $"RDP Vault {r!.Version} is downloaded and checked. Tap Details to install it."
                    : $"RDP Vault {r!.Version} is available (you have {AppVersion.Current}).";
    }

    private void ShowUpdateOverlay()
    {
        var r = _availableRelease;
        if (r == null) return;
        TxtUpdateOverlayTitle.Text = $"RDP Vault {r.Version} is available";
        string when = r.PublishedAt is { } d ? $"Released {d.LocalDateTime:d}. " : "";
        TxtUpdateOverlaySubtitle.Text = $"{when}You have {AppVersion.Current}. What's new:";
        TxtUpdateOverlayNotes.Text = r.UserNotes;
        PnlUpdateOverlayWarning.IsVisible = true;
        BtnUpdateOverlayDownload.IsVisible = r.FindAsset(UpdateChecker.AndroidAssetName) != null;
        _updateOverlayShowsRelease = true;
        ApplyUpdateOverlayState();
        OverlayUpdate.IsVisible = true;
    }

    private void ApplyUpdateOverlayState()
    {
        if (!_updateOverlayShowsRelease) return;
        var r = _availableRelease;
        bool ready = IsVerifiedApkReady;
        bool downloading = UpdateDownloading;

        PnlUpdateOverlayProgress.IsVisible = downloading || ready;
        BtnUpdateOverlayDownload.IsEnabled = !downloading;
        BtnUpdateOverlayDownload.Content = ready ? "Install now" : downloading ? "Downloading..." : "Download and install";
        BtnUpdateOverlayBackup.IsVisible = !downloading;
        BtnUpdateOverlaySkip.IsVisible = !downloading;
        BtnUpdateOverlayClose.Content = downloading ? "Cancel download" : "Later";
        if (ready)
        {
            ProgUpdateOverlay.IsIndeterminate = false;
            ProgUpdateOverlay.Value = 100;
            TxtUpdateOverlayProgress.Text = "Downloaded and checked: the file is signed by the RDP Vault publisher. Tap Install now, then Update.";
        }
    }

    private void ShowWhatsNewOverlay(AppVersion version, string notes)
    {
        _updateOverlayShowsRelease = false;
        TxtUpdateOverlayTitle.Text = $"What's new in RDP Vault {version}";
        TxtUpdateOverlaySubtitle.Text = "";
        TxtUpdateOverlayNotes.Text = notes;
        PnlUpdateOverlayWarning.IsVisible = false;
        PnlUpdateOverlayProgress.IsVisible = false;
        BtnUpdateOverlayDownload.IsVisible = false;
        BtnUpdateOverlayBackup.IsVisible = false;
        BtnUpdateOverlaySkip.IsVisible = false;
        BtnUpdateOverlayClose.Content = "Close";
        OverlayUpdate.IsVisible = true;
    }

    private async Task DownloadAndInstallUpdateAsync()
    {
        var release = _availableRelease;
        if (release == null || UpdateDownloading) return;

        if (_verifiedApkPath != null && _verifiedApkVersion == release.Version && File.Exists(_verifiedApkPath))
        {
            LaunchApkInstaller(_verifiedApkPath);
            return;
        }

        _updateDownloadCts = new CancellationTokenSource();
        var token = _updateDownloadCts.Token;
        ProgUpdateOverlay.IsIndeterminate = true;
        ProgUpdateOverlay.Value = 0;
        TxtUpdateOverlayProgress.Text = "Checking the release signature...";
        ApplyUpdateOverlayState();
        RefreshUpdateBanner();

        var progress = new Progress<DownloadProgress>(p => Dispatcher.UIThread.Post(() =>
        {
            if (p.Verifying)
            {
                ProgUpdateOverlay.IsIndeterminate = true;
                TxtUpdateOverlayProgress.Text = "Checking that the download is genuine...";
            }
            else if (p.Total > 0)
            {
                double pct = Math.Clamp(p.Received * 100.0 / p.Total, 0, 100);
                ProgUpdateOverlay.IsIndeterminate = false;
                ProgUpdateOverlay.Value = pct;
                TxtUpdateOverlayProgress.Text = $"Downloading: {pct:0}% ({p.Received / 1048576.0:0.0} of {p.Total / 1048576.0:0.0} MB). You can keep using the app.";
            }
            else
            {
                ProgUpdateOverlay.IsIndeterminate = true;
                TxtUpdateOverlayProgress.Text = $"Downloading: {p.Received / 1048576.0:0.0} MB...";
            }
        }));

        try
        {
            string dir = UpdateCacheDir;
            var download = await Task.Run(() => UpdateChecker.DownloadVerifiedAsync(release, UpdateChecker.AndroidAssetName, dir, progress, token));
            _verifiedApkPath = download.Path;
            _verifiedApkVersion = release.Version;
            _updateDownloadCts = null;
            ApplyUpdateOverlayState();
            _updateBannerDismissed = false;
            RefreshUpdateBanner();

            bool userIsHere = MainActivity.Instance?.IsInForeground == true && PanelUnlocked.IsVisible &&
                              OverlayUpdate.IsVisible && _updateOverlayShowsRelease;
            if (userIsHere)
                LaunchApkInstaller(download.Path);
            else
                ShowToast($"RDP Vault {release.Version} is downloaded and checked. Tap Details on the update banner to install it.");
        }
        catch (OperationCanceledException)
        {
            _updateDownloadCts = null;
            ApplyUpdateOverlayState();
            if (_updateOverlayShowsRelease) PnlUpdateOverlayProgress.IsVisible = true;
            ProgUpdateOverlay.IsIndeterminate = false;
            TxtUpdateOverlayProgress.Text = "Download paused. Tap Download and install to continue where it stopped.";
            RefreshUpdateBanner();
        }
        catch (Exception ex)
        {
            _updateDownloadCts = null;
            ApplyUpdateOverlayState();
            if (_updateOverlayShowsRelease) PnlUpdateOverlayProgress.IsVisible = true;
            ProgUpdateOverlay.IsIndeterminate = false;
            TxtUpdateOverlayProgress.Text = "Download failed: " + ex.Message + " Tap Download and install to try again.";
            RefreshUpdateBanner();
        }
    }

    private void LaunchApkInstaller(string apkPath)
    {
        var ctx = AndroidContext;
        try
        {
            if (ctx.PackageManager?.CanRequestPackageInstalls() == false)
            {
                var settings = new global::Android.Content.Intent(
                    global::Android.Provider.Settings.ActionManageUnknownAppSources,
                    global::Android.Net.Uri.Parse("package:" + ctx.PackageName));
                settings.AddFlags(global::Android.Content.ActivityFlags.NewTask);
                MainActivity.Instance?.BeginExternalActivity();
                ctx.StartActivity(settings);
                TxtUpdateOverlayProgress.Text = "Allow RDP Vault to install updates (one time), come back, then tap Install now.";
                return;
            }

            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, "com.rdpvault.app.fileprovider", new Java.IO.File(apkPath));
            var intent = new global::Android.Content.Intent(global::Android.Content.Intent.ActionView);
            intent.SetDataAndType(uri, ApkMimeType);
            intent.AddFlags(global::Android.Content.ActivityFlags.GrantReadUriPermission | global::Android.Content.ActivityFlags.NewTask);
            MainActivity.Instance?.BeginExternalActivity();
            ctx.StartActivity(intent);
            TxtUpdateOverlayProgress.Text = "Android's installer is open. Tap Update (never uninstall first). RDP Vault restarts after the update.";
        }
        catch (Exception ex)
        {
            TxtUpdateOverlayProgress.Text = "Could not open the installer: " + ex.Message;
            PnlUpdateOverlayProgress.IsVisible = true;
        }
    }
}

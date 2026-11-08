using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RDPVault;

public partial class SetupWindow : Window
{
    private string _logText = "";
    private bool _installFailed;
    private bool _installing;
    private readonly bool _autoUpgrade;
    private readonly bool _relaunchAfter;
    private readonly AppVersion? _installedVersion;

    public SetupWindow()
    {
        InitializeComponent();

        string[] args = Environment.GetCommandLineArgs();
        _autoUpgrade = args.Any(a => string.Equals(a, "--upgrade", StringComparison.OrdinalIgnoreCase));
        _relaunchAfter = args.Any(a => string.Equals(a, "--relaunch", StringComparison.OrdinalIgnoreCase));
        _installedVersion = InstallerService.InstalledVersion();

        var current = AppVersion.Current;
        if (File.Exists(InstallerService.InstalledExe))
        {
            BtnCleanInstall.IsVisible = InstallerService.InstalledVaultExists();
            if (_installedVersion is { } installed && installed > current)
            {
                Title = "Install an older version of RDP Vault?";
                TxtInstallTitle.Text = $"Install older version {current}";
                TxtInstallSubtitle.Text = $"Replaces the newer {installed} - not recommended";
                TxtVersionInfo.Text = $"This PC already has RDP Vault {installed}, which is newer than this file ({current}).";
                TxtVersionInfo.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#E8A030"));
            }
            else if (_installedVersion is { } same && same == current)
            {
                Title = "Reinstall RDP Vault";
                TxtInstallTitle.Text = $"Reinstall version {current}";
                TxtInstallSubtitle.Text = "Repairs shortcuts; keeps your vault and settings";
                TxtVersionInfo.Text = $"RDP Vault {current} is already installed on this PC.";
            }
            else
            {
                Title = "Upgrade RDP Vault";
                TxtInstallTitle.Text = $"Upgrade to version {current}";
                TxtInstallSubtitle.Text = "Keeps your vault and settings";
                TxtVersionInfo.Text = _installedVersion is { } older
                    ? $"Installed now: {older}. This file: {current}."
                    : $"This file: {current}.";
            }
        }
        else
        {
            TxtVersionInfo.Text = $"Version {current}";
        }

        if (_autoUpgrade)
        {
            Opened += async (_, _) => await BeginInstallAsync();
        }
    }

    private void BtnPortable_Click(object? sender, RoutedEventArgs e)
    {
        var main = new MainWindow();
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = main;
        }
        main.Show();
        Close();
    }

    private async void BtnCleanInstall_Click(object? sender, RoutedEventArgs e)
    {
        bool go = await Dialogs.ConfirmAsync(this, "Erase the installed vault?",
            $"Every profile and saved password in {AppPaths.InstalledVaultPath} will be permanently deleted, " +
            "including its automatic backup copy. Type ERASE to confirm.",
            confirmText: "Erase and install", danger: true, typeToConfirm: "ERASE");
        if (!go) return;

        if (!await ConfirmCloseRunningCopiesAsync()) return;

        try
        {
            SecurityEnforcer.ShredVault(AppPaths.InstalledVaultPath);
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(this, "Could not erase the vault", ex.Message, isError: true);
            return;
        }

        StartInstall();
    }

    private async void BtnInstall_Click(object? sender, RoutedEventArgs e) => await BeginInstallAsync();

    private async Task BeginInstallAsync()
    {
        if (_installing) return;

        var current = AppVersion.Current;
        if (_installedVersion is { } installed && installed > current)
        {
            bool downgrade = await Dialogs.ConfirmAsync(this, "Replace a newer version?",
                $"RDP Vault {installed} is installed, and this file is the older version {current}.\n\n" +
                "Older versions may not be able to open a vault saved by a newer one. Your vault file is kept, " +
                "but you might have to reinstall the newer version to open it again.\n\n" +
                "Download the latest version instead unless you have a specific reason.",
                confirmText: $"Install {current} anyway", danger: true);
            if (!downgrade) return;
        }

        if (!await ConfirmCloseRunningCopiesAsync()) return;
        StartInstall();
    }

    private async Task<bool> ConfirmCloseRunningCopiesAsync()
    {
        if (InstallerService.RunningInstanceCount() == 0) return true;

        if (_relaunchAfter)
        {
            TxtVersionInfo.Text = "Waiting for the previous RDP Vault window to close...";
            bool exited = await Task.Run(() => InstallerService.WaitForOtherInstancesToExit(TimeSpan.FromSeconds(15)));
            if (exited) return true;
        }

        return await Dialogs.ConfirmAsync(this, "RDP Vault is still open",
            "Another RDP Vault window is running in your session. It has to close before the program file can be replaced.\n\n" +
            "Anything not yet saved in that window is lost, and Remote Desktop windows it opened may close as well. " +
            "Your vault file is not affected.",
            confirmText: "Close it and continue");
    }

    private void StartInstall()
    {
        _installing = true;
        PnlSelection.IsVisible = false;
        PnlProgress.IsVisible = true;
        TxtProgressTitle.Text = _installedVersion == null ? "INSTALLING RDP VAULT" : $"INSTALLING RDP VAULT {AppVersion.Current}";
        ProgInstall.IsIndeterminate = true;
        ProgInstall.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#005FB8"));

        _ = Task.Run(() =>
        {
            try
            {
                InstallerService.InstallWithProgress(Log);
                Dispatcher.UIThread.Post(() =>
                {
                    ProgInstall.IsIndeterminate = false;
                    ProgInstall.Value = 100;
                    Log("Installation completed successfully.");
                    if (_relaunchAfter)
                    {
                        StartInstalledVerified();
                        return;
                    }
                    BtnFinish.IsVisible = true;
                });
            }
            catch (Exception ex)
            {
                bool intact = ex is not InstallFailedException f || f.PreviousVersionIntact;
                _installFailed = true;
                Dispatcher.UIThread.Post(() =>
                {
                    ShowFailure("ERROR: " + ex.Message);
                    bool hasCopy = File.Exists(InstallerService.InstalledExe);
                    if (hasCopy && intact)
                        Log("Your previous installation was put back or never changed. Your vault was not touched.");
                    else if (hasCopy)
                        Log("The previous version could not be put back automatically. Your vault was not touched; run this installer again.");
                    else
                        Log("Nothing was installed. Your vault was not touched.");
                    OfferPreviousOrClose(hasCopy && intact && _relaunchAfter);
                });
            }
        });
    }

    private bool _offerPrevious;

    private void ShowFailure(string message)
    {
        ProgInstall.IsIndeterminate = false;
        ProgInstall.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FF6B6B"));
        Log(message);
    }

    private void OfferPreviousOrClose(bool offerPrevious)
    {
        _offerPrevious = offerPrevious;
        string label = offerPrevious ? "Open RDP Vault" : "Close";
        BtnFinish.Content = label;
        BtnFinish.Classes.Clear();
        if (offerPrevious) BtnFinish.Classes.Add("Accent");
        Avalonia.Automation.AutomationProperties.SetName(BtnFinish, label);
        BtnFinish.IsVisible = true;
    }

    private void StartInstalledVerified()
    {
        BtnFinish.IsVisible = false;
        ProgInstall.IsIndeterminate = true;
        Log("Starting the new version and waiting for it to open...");
        _ = Task.Run(() =>
        {
            var outcome = InstallerService.LaunchInstalledAndVerify(Log, TimeSpan.FromSeconds(30));
            Dispatcher.UIThread.Post(() =>
            {
                switch (outcome)
                {
                    case InstallerService.LaunchOutcome.Started:
                        Environment.Exit(0);
                        break;
                    case InstallerService.LaunchOutcome.RolledBack:
                        _installFailed = true;
                        ShowFailure("The new version did not start, so the previous version was restored and opened. Your vault was not touched.");
                        OfferPreviousOrClose(false);
                        break;
                    default:
                        _installFailed = true;
                        ShowFailure("RDP Vault could not be started. Your vault was not touched. Run this installer again, or start RDP Vault from the Start menu.");
                        OfferPreviousOrClose(false);
                        break;
                }
            });
        });
    }

    private void BtnFinish_Click(object? sender, RoutedEventArgs e)
    {
        if (_installFailed)
        {
            if (_offerPrevious) InstallerService.LaunchInstalledAndExit();
            Close();
            return;
        }
        StartInstalledVerified();
    }

    private void Log(string message) => Dispatcher.UIThread.Post(() =>
    {
        _logText += $"[{DateTime.Now:HH:mm:ss}] {message}\n";
        TxtLog.Text = _logText;
        ScrollLog.ScrollToEnd();
    });
}

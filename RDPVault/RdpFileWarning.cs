using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RDPVault;

public enum RdpFileWarningState
{
    WindowsDefault,
    TurnedOff,
    Unknown
}

public static class RdpFileWarning
{
    public const string PolicyKeyPath = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services\Client";
    public const string PolicyValueName = "RedirectionWarningDialogVersion";
    public const string ConsentKeyPath = @"Software\Microsoft\Terminal Server Client";
    public const string ConsentValueName = "RdpLaunchConsentAccepted";

    public static RdpFileWarningState PolicyState()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath, writable: false);
            return key?.GetValue(PolicyValueName) is int v && v == 1 ? RdpFileWarningState.TurnedOff : RdpFileWarningState.WindowsDefault;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return RdpFileWarningState.Unknown;
        }
    }

    public static void AcceptUserConsent()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(ConsentKeyPath, writable: true);
            if (key.GetValue(ConsentValueName) is int v && v == 1) return;
            key.SetValue(ConsentValueName, 1, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
    }

    public static string PolicyCommandArguments(bool turnOff) => turnOff
        ? $"add \"HKLM\\{PolicyKeyPath}\" /v {PolicyValueName} /t REG_DWORD /d 1 /f"
        : $"delete \"HKLM\\{PolicyKeyPath}\" /v {PolicyValueName} /f";

    public static async Task<string?> SetPolicyElevatedAsync(bool turnOff, IntPtr owner)
    {
        if (turnOff) AcceptUserConsent();
        var psi = new ProcessStartInfo
        {
            FileName = System.IO.Path.Combine(Environment.SystemDirectory, "reg.exe"),
            Arguments = PolicyCommandArguments(turnOff),
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            ErrorDialog = owner != IntPtr.Zero,
            ErrorDialogParentHandle = owner
        };
        try
        {
            using var process = Process.Start(psi);
            if (process == null) return "Windows did not start the change.";
            await process.WaitForExitAsync().ConfigureAwait(false);
            bool wanted = PolicyState() == (turnOff ? RdpFileWarningState.TurnedOff : RdpFileWarningState.WindowsDefault);
            return wanted ? null : "Windows did not apply the change.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "Administrator permission was not given, so nothing was changed.";
        }
        catch (Win32Exception ex)
        {
            return ex.Message;
        }
    }
}

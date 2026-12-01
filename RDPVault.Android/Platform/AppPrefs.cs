using System;
using System.Collections.Generic;
using Android.Content;

namespace RDPVault.Android.Platform;

public static class AppPrefs
{
    private const string StoreName = "rdpvault_ui_prefs";

    public const string KeyAutoTypePromptSuppressed = "autotype_prompt_suppressed";
    public const string KeyAllowScreenshots = "allow_screenshots";
    public const string KeyPreflightEnabled = "preflight_enabled";
    public const string KeyLastExportUtcTicks = "last_export_utc_ticks";
    public const string KeyLastVaultChangeUtcTicks = "last_vault_change_utc_ticks";
    public const string KeyBackupReminderDismissedTicks = "backup_reminder_dismissed_ticks";
    public const string KeyHasSeenGestureHelp = "has_seen_gesture_help";
    public const string KeyAutoKeyboardOnText = "session_auto_keyboard_on_text";
    public const string KeySessionToolbarOffset = "session_toolbar_offset";
    public const string KeySessionToolbarOffsetY = "session_toolbar_offset_y";
    public const string KeyPendingCertPins = "pending_cert_pins";
    public const string KeyAutoUpdateCheck = "auto_update_check";
    public const string KeyLastUpdateCheckUtcTicks = "last_update_check_utc_ticks";
    public const string KeySkippedUpdateVersion = "skipped_update_version";
    public const string KeyLastSeenVersion = "last_seen_version";
    public const string KeyVerifyCertificates = "verify_certificates";

    private static readonly object _certLock = new();

    private static ISharedPreferences? Store
    {
        get
        {
            try
            {
                var ctx = global::Android.App.Application.Context;
                return ctx?.GetSharedPreferences(StoreName, FileCreationMode.Private);
            }
            catch
            {
                return null;
            }
        }
    }

    public static bool GetBool(string key, bool fallback = false)
    {
        try { return Store?.GetBoolean(key, fallback) ?? fallback; }
        catch { return fallback; }
    }

    public static void SetBool(string key, bool value)
    {
        try
        {
            var editor = Store?.Edit();
            editor?.PutBoolean(key, value);
            editor?.Apply();
        }
        catch { }
    }

    public static long GetLong(string key, long fallback = 0)
    {
        try { return Store?.GetLong(key, fallback) ?? fallback; }
        catch { return fallback; }
    }

    public static void SetLong(string key, long value)
    {
        try
        {
            var editor = Store?.Edit();
            editor?.PutLong(key, value);
            editor?.Apply();
        }
        catch { }
    }

    public static string GetString(string key, string fallback = "")
    {
        try { return Store?.GetString(key, fallback) ?? fallback; }
        catch { return fallback; }
    }

    public static void SetString(string key, string value)
    {
        try
        {
            var editor = Store?.Edit();
            editor?.PutString(key, value);
            editor?.Apply();
        }
        catch { }
    }

    public static void StagePendingCertPin(string profileId, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(fingerprint)) return;
        lock (_certLock)
        {
            var map = ReadPendingCertMapInternal();
            map[profileId.Trim()] = fingerprint.Trim();
            WritePendingCertMapInternal(map);
        }
    }

    public static Dictionary<string, string> GetStagedCertPins()
    {
        lock (_certLock)
        {
            return ReadPendingCertMapInternal();
        }
    }

    public static void ClearStagedCertPins()
    {
        lock (_certLock)
        {
            SetString(KeyPendingCertPins, "");
        }
    }

    private static Dictionary<string, string> ReadPendingCertMapInternal()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string raw = GetString(KeyPendingCertPins, "");
        if (string.IsNullOrWhiteSpace(raw)) return map;
        foreach (string entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = entry.IndexOf('=');
            if (eq > 0 && eq < entry.Length - 1)
            {
                map[entry[..eq]] = entry[(eq + 1)..];
            }
        }
        return map;
    }

    private static void WritePendingCertMapInternal(Dictionary<string, string> map)
    {
        if (map.Count == 0)
        {
            SetString(KeyPendingCertPins, "");
            return;
        }
        var parts = new List<string>(map.Count);
        foreach (var kv in map)
        {
            parts.Add($"{kv.Key}={kv.Value}");
        }
        SetString(KeyPendingCertPins, string.Join(";", parts));
    }

    public static void MarkVaultChanged() => SetLong(KeyLastVaultChangeUtcTicks, DateTime.UtcNow.Ticks);
    public static void MarkVaultExported() => SetLong(KeyLastExportUtcTicks, DateTime.UtcNow.Ticks);

    public static bool ShouldNagAboutBackup()
    {
        long changed = GetLong(KeyLastVaultChangeUtcTicks);
        if (changed == 0) return false;
        if (GetLong(KeyLastExportUtcTicks) >= changed) return false;
        if (GetLong(KeyBackupReminderDismissedTicks) >= changed) return false;
        return true;
    }

    public static void DismissBackupReminder() => SetLong(KeyBackupReminderDismissedTicks, DateTime.UtcNow.Ticks);
}

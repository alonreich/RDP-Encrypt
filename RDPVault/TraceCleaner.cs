using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace RDPVault;

public readonly struct SweepReport
{
    public int ItemsCleaned { get; init; }
    public int ItemsLocked { get; init; }
    public bool AllClean => ItemsLocked == 0;
}

public static class TraceCleaner
{
    private static readonly object Gate = new();
    private static SweepScope _scope = SweepScope.OwnHostsOnly;
    private static string[] _hosts = Array.Empty<string>();
    private static bool _deepSweep;
    private static int _itemsCleaned;
    private static int _itemsLocked;

    public static void Configure(SweepScope scope, IEnumerable<string> hosts, bool deepSweep)
    {
        lock (Gate)
        {
            _scope = scope;
            _deepSweep = deepSweep;
            _hosts = hosts.Where(h => !string.IsNullOrWhiteSpace(h))
                          .Select(h => h.Trim())
                          .Distinct(StringComparer.OrdinalIgnoreCase)
                          .ToArray();
        }
    }

    public static void ForgetHosts()
    {
        lock (Gate) _hosts = Array.Empty<string>();
    }

    private static (SweepScope scope, string[] hosts) Snapshot()
    {
        lock (Gate) return (_scope, _hosts);
    }

    private static bool Everything => Snapshot().scope == SweepScope.Everything;

    private static bool DeepSweepEnabled
    {
        get { lock (Gate) return _deepSweep; }
    }

    private static bool MentionsTargetHost(string text, string[]? explicitHosts)
    {
        if (explicitHosts != null && explicitHosts.Length > 0)
            return explicitHosts.Any(h => ContainsHost(text, h));

        var (_, hosts) = Snapshot();
        return hosts.Any(h => ContainsHost(text, h));
    }

    private static bool AnyHost(IEnumerable<string> hosts, string text) => hosts.Any(h => ContainsHost(text, h));

    // A whole-host match: "pc1" matches "pc1", "pc1:3389" and "TERMSRV/pc1", but not "pc10",
    // "pc1.contoso.local" or the "SRV" inside "TERMSRV". Plain substring matching used to wipe
    // history and saved credentials of unrelated computers.
    internal static bool ContainsHost(string text, string host)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(host)) return false;
        host = host.Trim();
        int start = 0;
        while (start <= text.Length - host.Length)
        {
            int i = text.IndexOf(host, start, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return false;
            int end = i + host.Length;
            bool leftOk = i == 0 || !IsHostChar(text[i - 1]);
            bool rightOk = end >= text.Length || !IsHostChar(text[end]);
            if (leftOk && rightOk) return true;
            start = i + 1;
        }
        return false;
    }

    private static bool IsHostChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '.' or '_';


    public static SweepReport Sweep()
    {
        _itemsCleaned = 0;
        _itemsLocked = 0;
        RegistryHistory();
        DefaultRdpFile();
        JumpLists();
        RecentItems();
        TempLaunchers();
        if (Everything) { UserAssist(); Prefetch(); }
        return new SweepReport { ItemsCleaned = _itemsCleaned, ItemsLocked = _itemsLocked };
    }

    public static SweepReport SweepHosts(IEnumerable<string> hosts)
    {
        _itemsCleaned = 0;
        _itemsLocked = 0;
        string[] targetHosts = hosts.Where(h => !string.IsNullOrWhiteSpace(h))
                                    .Select(h => h.Trim())
                                    .Distinct(StringComparer.OrdinalIgnoreCase)
                                    .ToArray();
        if (targetHosts.Length == 0) return new SweepReport();

        RegistryHistory(targetHosts);
        DefaultRdpFile(targetHosts);
        JumpLists(targetHosts);
        RecentItems(targetHosts);
        TempLaunchers();
        // Saved Remote Desktop credentials belong to the user; they are removed only with the
        // opt-in Deep sweep (the vault's own session credentials are released by RdpLauncher).
        if (DeepSweepEnabled) DeleteSavedRdpCredentials(targetHosts);
        return new SweepReport { ItemsCleaned = _itemsCleaned, ItemsLocked = _itemsLocked };
    }

    public static SweepReport DeepSweep()
    {
        var report = Sweep();
        DeleteSavedRdpCredentials();
        return report;
    }


    private static void RegistryHistory(string[]? explicitHosts = null)
    {
        TryRun(() =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Terminal Server Client", writable: true);
            if (key == null) return;

            var liveHosts = RdpLauncher.GetLiveHosts();

            if (Everything && (explicitHosts == null || explicitHosts.Length == 0))
            {
                foreach (var name in key.GetValueNames())
                {
                    if (name.StartsWith("MRU", StringComparison.OrdinalIgnoreCase))
                    {
                        string val = key.GetValue(name)?.ToString() ?? "";
                        if (!AnyHost(liveHosts, val))
                            key.DeleteValue(name, throwOnMissingValue: false);
                    }
                }

                using (var def = key.OpenSubKey("Default", writable: true))
                {
                    if (def != null)
                    {
                        foreach (var name in def.GetValueNames())
                        {
                            string val = def.GetValue(name)?.ToString() ?? "";
                            if (!AnyHost(liveHosts, val))
                                def.DeleteValue(name, throwOnMissingValue: false);
                        }
                    }
                }

                using (var servers = key.OpenSubKey("Servers", writable: true))
                {
                    if (servers != null)
                    {
                        foreach (string sub in servers.GetSubKeyNames())
                        {
                            if (!AnyHost(liveHosts, sub))
                                servers.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
                        }
                    }
                }
                return;
            }

            foreach (var name in key.GetValueNames())
            {
                if (!name.StartsWith("MRU", StringComparison.OrdinalIgnoreCase)) continue;
                string val = key.GetValue(name)?.ToString() ?? "";
                if (AnyHost(liveHosts, val)) continue;
                if (MentionsTargetHost(val, explicitHosts))
                    key.DeleteValue(name, throwOnMissingValue: false);
            }

            using (var def = key.OpenSubKey("Default", writable: true))
            {
                if (def != null)
                    foreach (var name in def.GetValueNames())
                    {
                        string val = def.GetValue(name)?.ToString() ?? "";
                        if (AnyHost(liveHosts, val)) continue;
                        if (MentionsTargetHost(val, explicitHosts))
                            def.DeleteValue(name, throwOnMissingValue: false);
                    }
            }

            using (var servers = key.OpenSubKey("Servers", writable: true))
            {
                if (servers != null)
                    foreach (string sub in servers.GetSubKeyNames())
                    {
                        if (AnyHost(liveHosts, sub)) continue;
                        if (MentionsTargetHost(sub, explicitHosts))
                            servers.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
                    }
            }
        });
    }


    private static void DefaultRdpFile(string[]? explicitHosts = null)
    {
        TryRun(() =>
        {
            foreach (string path in new[]
                     {
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Default.rdp"),
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "Default.rdp")
                     })
            {
                if (!File.Exists(path)) continue;
                if (!Everything && !MentionsTargetHost(File.ReadAllText(path), explicitHosts)) continue;
                TryDeleteFile(path);
            }
        });
    }

    private static void JumpLists(string[]? explicitHosts = null)
    {
        TryRun(() =>
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                      "Microsoft", "Windows", "Recent", "AutomaticDestinations");
            if (!Directory.Exists(dir)) return;

            byte[] probe = Encoding.Unicode.GetBytes("mstsc");
            foreach (string file in Directory.GetFiles(dir, "*.automaticDestinations-ms"))
            {
                try
                {
                    byte[] data = File.ReadAllBytes(file);
                    if (IndexOf(data, probe) < 0) continue;

                    if (!Everything)
                    {
                        string asText = Encoding.Unicode.GetString(data);
                        if (!MentionsTargetHost(asText, explicitHosts)) continue;
                    }
                    TryDeleteFile(file);
                }
                catch { _itemsLocked++; }
            }
        });
    }

    private static void RecentItems(string[]? explicitHosts = null)
    {
        TryRun(() =>
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                      "Microsoft", "Windows", "Recent");
            if (!Directory.Exists(dir)) return;

            foreach (string file in Directory.GetFiles(dir, "*.rdp*"))
            {
                string name = Path.GetFileName(file);
                bool ours = name.StartsWith("rdpv_", StringComparison.OrdinalIgnoreCase) || MentionsTargetHost(name, explicitHosts);
                if (!Everything && !ours) continue;
                TryDeleteFile(file);
            }
        });
    }

    public static void TempLaunchers()
    {
        TryRun(() =>
        {
            var liveTempFiles = RdpLauncher.GetLiveTempFiles();
            foreach (string file in Directory.GetFiles(Path.GetTempPath(), "rdpv_*.rdp"))
            {
                if (liveTempFiles.Contains(file)) continue;
                TryDeleteFile(file);
            }
        });
    }

    public static void CleanBundleResidue()
    {
        TryRun(() =>
        {
            string netTemp = Path.Combine(Path.GetTempPath(), ".net", "RDPVault");
            if (Directory.Exists(netTemp))
            {
                try { Directory.Delete(netTemp, recursive: true); } catch { }
            }
        });
    }


    private static void UserAssist()
    {
        TryRun(() =>
        {
            using var ua = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\UserAssist", writable: true);
            if (ua == null) return;

            foreach (string guid in ua.GetSubKeyNames())
            {
                using var count = ua.OpenSubKey(guid + @"\Count", writable: true);
                if (count == null) continue;
                foreach (string value in count.GetValueNames())
                    if (Rot13(value).Contains("mstsc", StringComparison.OrdinalIgnoreCase))
                        count.DeleteValue(value, throwOnMissingValue: false);
            }
        });
    }

    private static void Prefetch()
    {
        TryRun(() =>
        {
            string prefetch = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
            if (!Directory.Exists(prefetch)) return;
            foreach (string file in Directory.GetFiles(prefetch, "MSTSC.EXE-*.pf"))
            {
                try { File.Delete(file); } catch { }
            }
        });
    }


    public static void DeleteSavedRdpCredentials(string[]? explicitHosts = null)
    {
        TryRun(() =>
        {
            if (!CredEnumerateW(null, 0, out int count, out IntPtr pCreds)) return;
            try
            {
                var liveHosts = RdpLauncher.GetLiveHosts();
                IntPtr[] creds = new IntPtr[count];
                Marshal.Copy(pCreds, creds, 0, count);

                foreach (IntPtr p in creds)
                {
                    var c = Marshal.PtrToStructure<CREDENTIAL>(p);
                    string? target = Marshal.PtrToStringUni(c.TargetName);
                    if (target == null) continue;
                    if (!target.StartsWith("TERMSRV/", StringComparison.OrdinalIgnoreCase)) continue;
                    // Only the part after "TERMSRV/" names a computer.
                    string server = target.Substring("TERMSRV/".Length);
                    if (AnyHost(liveHosts, server)) continue;
                    if (!Everything && !MentionsTargetHost(server, explicitHosts)) continue;
                    _ = CredDeleteW(target, c.Type, 0);
                }
            }
            finally { CredFree(pCreds); }
        });
    }


    private static void TryRun(Action a)
    {
        try { a(); } catch {}
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                _itemsCleaned++;
            }
        }
        catch (IOException)
        {
            _itemsLocked++;
        }
        catch (UnauthorizedAccessException)
        {
            _itemsLocked++;
        }
        catch { }
    }

    private static string Rot13(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if (ch is >= 'a' and <= 'z') sb.Append((char)('a' + (ch - 'a' + 13) % 26));
            else if (ch is >= 'A' and <= 'Z') sb.Append((char)('A' + (ch - 'A' + 13) % 26));
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && haystack[i + j] == needle[j]) j++;
            if (j == needle.Length) return i;
        }
        return -1;
    }


    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredEnumerateW(string? filter, int flags, out int count, out IntPtr pCredentials);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string target, int type, int reserved);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr cred);
}

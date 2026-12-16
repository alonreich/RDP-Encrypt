using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Threading;
using Microsoft.Win32;

namespace RDPVault;

public sealed class ActiveSessionInfo
{
    public Process Process { get; }
    public RdpProfile Profile { get; }
    public string ProfileId { get; }
    public string ProfileName { get; }
    public string Host { get; }
    public int Port { get; }
    public string? TempRdpPath { get; }
    public DateTime StartedAt { get; }

    private readonly TaskCompletionSource _cleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task CleanupCompleted => _cleanup.Task;
    internal void MarkCleanupCompleted() => _cleanup.TrySetResult();

    public ActiveSessionInfo(Process process, RdpProfile profile, string? tempRdpPath = null)
    {
        Process = process;
        Profile = profile;
        ProfileId = profile.Id;
        ProfileName = profile.Name;
        Host = profile.Host;
        Port = profile.Port;
        TempRdpPath = tempRdpPath;
        StartedAt = DateTime.UtcNow;
    }

    public bool HasExited
    {
        get
        {
            try { return Process.HasExited; }
            catch { return true; }
        }
    }
}

public static class RdpLauncher
{
    public static volatile bool SkipWaitRequested;
    public static void RequestSkipCurrentWait() => SkipWaitRequested = true;

    private static readonly List<ActiveSessionInfo> LiveSessions = new();
    private static readonly object Gate = new();

    public static event Action<string>? SessionEnded;
    public static event Action<string>? SessionStarted;
    public static event Action<string>? LaunchFailed;
    public static event Action<string>? LaunchCancelled;

    public static string? LastFailureDetails { get; private set; }

    private static void Fail(string plainMessage, Exception? ex = null)
    {
        LastFailureDetails = ex?.Message;
        LaunchFailed?.Invoke(plainMessage);
    }

    private static void Cancelled(string message) => LaunchCancelled?.Invoke(message);

    public static ActiveSessionInfo? FindActiveSession(RdpProfile p)
    {
        lock (Gate)
        {
            LiveSessions.RemoveAll(s => s.HasExited);
            return LiveSessions.FirstOrDefault(s =>
                s.ProfileId == p.Id ||
                (string.Equals(s.Host, p.Host, StringComparison.OrdinalIgnoreCase) && s.Port == p.Port));
        }
    }

    private static bool OtherLiveSessionUsesAddress(ActiveSessionInfo session)
    {
        string address = FullAddress(session.Profile);
        lock (Gate)
        {
            return LiveSessions.Any(s => !ReferenceEquals(s, session) && !s.HasExited &&
                string.Equals(FullAddress(s.Profile), address, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static async Task DisconnectSessionAndWaitAsync(ActiveSessionInfo session, TimeSpan timeout)
    {
        DisconnectSession(session);
        try { await session.CleanupCompleted.WaitAsync(timeout); }
        catch (TimeoutException) { }
    }

    public static void DisconnectSession(ActiveSessionInfo session)
    {
        try
        {
            if (!session.Process.HasExited)
                session.Process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    public static HashSet<string> GetLiveHosts()
    {
        lock (Gate)
        {
            LiveSessions.RemoveAll(s => s.HasExited);
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in LiveSessions)
            {
                if (!string.IsNullOrWhiteSpace(s.Host))
                {
                    hosts.Add(s.Host.Trim());
                }
            }
            return hosts;
        }
    }

    public static HashSet<string> GetLiveTempFiles()
    {
        lock (Gate)
        {
            LiveSessions.RemoveAll(s => s.HasExited);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in LiveSessions)
            {
                if (!string.IsNullOrEmpty(s.TempRdpPath))
                {
                    files.Add(s.TempRdpPath);
                }
            }
            return files;
        }
    }


    public static bool Launch(RdpProfile p)
    {
        _ = LaunchAsync(p);
        return true;
    }

    public static Task<bool> LaunchAsync(RdpProfile p) => LaunchAsync(p, null, System.Threading.CancellationToken.None);

    public static async Task<bool> LaunchAsync(
        RdpProfile p,
        Action<LaunchProgressUpdate>? progress,
        System.Threading.CancellationToken ct = default)
    {
        SessionManager.Current.BeginConnecting();
        try
        {
            return await LaunchCoreAsync(p, progress, ct);
        }
        finally
        {
            SessionManager.Current.EndConnecting();
        }
    }

    private static async Task<bool> LaunchCoreAsync(
        RdpProfile p,
        Action<LaunchProgressUpdate>? progress,
        System.Threading.CancellationToken ct)
    {
        LastFailureDetails = null;
        p = p.Clone();
        try
        {
            var ep = ConnectionEndpoint.FromProfile(p);
            p.Host = ep.Host;
            p.Port = ep.Port;
        }
        catch (ArgumentException ex) { LaunchFailed?.Invoke(ex.Message); return false; }

        var preparation = new WindowsConnectionPreparation();
        try
        {
            await preparation.RunAsync(p, progress, () => SkipWaitRequested, () => SkipWaitRequested = false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Cancelled("Connection cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            Fail(preparation.IsWaking
                ? "Wake-on-LAN failed. " + ex.Message
                : "The port knock could not be sent. " + ex.Message, ex);
            return false;
        }

        progress?.Invoke(new LaunchProgressUpdate
        {
            Step = "Preparing Connection",
            Details = $"Preparing the connection to {p.DisplayHost}...",
            IsIndeterminate = true
        });

        string tempRdp = Path.Combine(Path.GetTempPath(), $"rdpv_{p.Id}_{Guid.NewGuid():N}.rdp");
        try
        {
            File.WriteAllText(tempRdp, BuildRdpFile(p), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Fail("Could not create the temporary connection file. Check that the Windows temp folder is writable and the drive has free space.", ex);
            return false;
        }

        var credLeases = new List<(string Target, string LeaseId)>();
        if (p.HasPassword && !string.IsNullOrEmpty(p.Username))
        {
            progress?.Invoke(new LaunchProgressUpdate
            {
                Step = "Session Credentials",
                Details = "Writing session-scoped credentials to Windows Credential Manager...",
                IsIndeterminate = true
            });
            foreach (string target in CredentialTargets(p))
            {
                var acquireResult = SessionCredentialCoordinator.Acquire(target, p.Username, p.Password, out string leaseId);
                if (acquireResult == SessionCredentialCoordinator.CredentialAcquireResult.Success)
                {
                    credLeases.Add((target, leaseId));
                }
                else
                {
                    foreach (var (t, l) in credLeases) SessionCredentialCoordinator.Release(t, l);
                    TryDelete(tempRdp);

                    if (acquireResult == SessionCredentialCoordinator.CredentialAcquireResult.Conflict)
                    {
                        LaunchFailed?.Invoke($"Another active session to target '{target}' is using different credentials. Connection aborted to prevent hijacking.");
                    }
                    else
                    {
                        LaunchFailed?.Invoke($"Failed to write session credentials for target '{target}' to Windows Credential Manager.");
                    }
                    return false;
                }
            }
        }

        RestoreCertPin(p);
        RdpFileWarning.AcceptUserConsent();

        progress?.Invoke(new LaunchProgressUpdate
        {
            Step = "Starting Remote Desktop",
            Details = "Spawning mstsc.exe process...",
            IsIndeterminate = true
        });

        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "mstsc.exe"),
            Arguments = $"\"{tempRdp}\"",
            UseShellExecute = false
        };

        Process? proc;
        try { proc = Process.Start(psi); }
        catch (Exception ex)
        {
            TryDelete(tempRdp);
            foreach (var (t, l) in credLeases) SessionCredentialCoordinator.Release(t, l);
            RemoveCertPin(p);
            Fail("Windows could not start Remote Desktop Connection (mstsc.exe). Check that it is installed and not blocked on this PC.", ex);
            return false;
        }
        if (proc == null)
        {
            TryDelete(tempRdp);
            foreach (var (t, l) in credLeases) SessionCredentialCoordinator.Release(t, l);
            RemoveCertPin(p);
            LaunchFailed?.Invoke("Windows could not start Remote Desktop.");
            return false;
        }

        proc.EnableRaisingEvents = true;
        var sessionInfo = new ActiveSessionInfo(proc, p, tempRdp);
        lock (Gate)
        {
            LiveSessions.RemoveAll(pr => pr.HasExited);
            LiveSessions.Add(sessionInfo);
        }
        SessionStarted?.Invoke(p.Name);

        progress?.Invoke(new LaunchProgressUpdate
        {
            Step = "Connected",
            Details = $"Remote Desktop window opened for {p.Name}.",
            IsIndeterminate = false,
            ProgressPercent = 100
        });

        string profileName = p.Name;
        string targetHost = p.Host;

        _ = Task.Run(async () =>
        {
            try
            {
                if (proc.HasExited && proc.ExitCode != 0)
                {
                    await Task.Delay(3000);
                }
                else
                {
                    await proc.WaitForExitAsync();
                }
            }
            catch {}

            SweepReport report = new();
            try
            {
                if (!OtherLiveSessionUsesAddress(sessionInfo)) CaptureCertPin(p);
                TryDelete(tempRdp);
                foreach (var (t, l) in credLeases) SessionCredentialCoordinator.Release(t, l);

                report = TraceCleaner.SweepHosts(new[] { targetHost });
                TraceCleaner.Sweep();
            }
            catch { }
            finally
            {
                lock (Gate)
                {
                    LiveSessions.Remove(sessionInfo);
                }
                try { proc.Dispose(); } catch { }
                sessionInfo.MarkCleanupCompleted();
            }

            string sweepStatus = report.ItemsLocked > 0
                ? $"{profileName} closed - traces cleaned ({report.ItemsLocked} locked file queued for next sweep)."
                : $"{profileName} closed - local traces cleaned.";
            SessionEnded?.Invoke(sweepStatus);
        });

        return true;
    }

    public enum ProbeResult { Connected, RemoteDesktopClosed, HostUnreachable }

    public static async Task<ProbeResult> ProbeRdpConnectionAsync(string host, int port, Process proc, System.Threading.CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
                return ProbeResult.RemoteDesktopClosed;

            bool reached = false;
            try
            {
                using var tcp = new TcpClient();
                using var connectCts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                using var linkedCts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct, connectCts.Token);
                await tcp.ConnectAsync(host, port, linkedCts.Token).ConfigureAwait(false);
                reached = tcp.Connected;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
            }

            if (reached)
            {
                await Task.Delay(1200, ct).ConfigureAwait(false);
                return proc.HasExited ? ProbeResult.RemoteDesktopClosed : ProbeResult.Connected;
            }

            await Task.Delay(350, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        return proc.HasExited ? ProbeResult.RemoteDesktopClosed : ProbeResult.HostUnreachable;
    }

    public static async Task<bool> WatchStartupAsync(Process proc, TimeSpan window, System.Threading.CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + window;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try { if (proc.HasExited) return true; }
            catch { return true; }
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        try { return proc.HasExited; }
        catch { return true; }
    }

    public static void KillAll()
    {
        lock (Gate)
        {
            foreach (var session in LiveSessions)
            {
                try { if (!session.Process.HasExited) session.Process.Kill(entireProcessTree: true); }
                catch { }
            }
            LiveSessions.Clear();
            SessionCredentialCoordinator.PurgeAll();
        }
    }

    public static int LiveCount()
    {
        lock (Gate)
        {
            LiveSessions.RemoveAll(pr => pr.HasExited);
            return LiveSessions.Count;
        }
    }

    public static bool AnyLive() => LiveCount() > 0;


    private static string BuildRdpFile(RdpProfile p)
    {
        var settings = SessionManager.Current.Payload?.Settings;
        bool useMulti = p.ResolveUseMultiMon(settings);
        bool fullScreen = p.ResolveFullScreen(settings);

        bool suppressWarnings = p.ResolveSuppressCertWarnings(settings);
        int authLevel = suppressWarnings ? 0 : 2;

        bool followsDefaults = string.IsNullOrWhiteSpace(p.ResolutionPreset) ||
                               string.Equals(p.ResolutionPreset, "InheritGlobal", StringComparison.OrdinalIgnoreCase);


        var (width, height, matchDevice) = p.ResolveResolution(settings);
        bool smartSizing = p.ResolveSmartSizing(settings);
        bool emitExplicitSize = !fullScreen || (!useMulti && !followsDefaults && !matchDevice);
        var sb = new StringBuilder();
        sb.AppendLine("screen mode id:i:" + (fullScreen ? 2 : 1));
        if (emitExplicitSize)
        {
            sb.AppendLine($"desktopwidth:i:{width}");
            sb.AppendLine($"desktopheight:i:{height}");
        }
        if (smartSizing || (fullScreen && emitExplicitSize))
        {
            sb.AppendLine("smart sizing:i:1");
        }
        sb.AppendLine("use multimon:i:" + (useMulti ? "1" : "0"));
        sb.AppendLine("session bpp:i:32");
        sb.AppendLine($"winposstr:s:0,1,0,0,{Math.Max(800, width)},{Math.Max(600, height)}");
        sb.AppendLine("compression:i:1");
        sb.AppendLine("keyboardhook:i:2");
        sb.AppendLine("audiocapturemode:i:0");
        sb.AppendLine("videoplaybackmode:i:1");
        sb.AppendLine("connection type:i:7");
        sb.AppendLine("networkautodetect:i:1");
        sb.AppendLine("bandwidthautodetect:i:1");
        sb.AppendLine("displayconnectionbar:i:1");
        sb.AppendLine("disable wallpaper:i:0");
        sb.AppendLine("allow font smoothing:i:1");
        sb.AppendLine("allow desktop composition:i:1");
        sb.AppendLine("disable full window drag:i:0");
        sb.AppendLine("disable menu anims:i:0");
        sb.AppendLine("disable themes:i:0");
        sb.AppendLine("disable cursor setting:i:0");
        sb.AppendLine("bitmapcachepersistenable:i:1");
        sb.AppendLine("full address:s:" + FullAddress(p));
        sb.AppendLine($"server port:i:{p.Port}");
        sb.AppendLine("audiomode:i:0");
        sb.AppendLine("redirectprinters:i:" + (p.AllowPrinters ? 1 : 0));
        sb.AppendLine("redirectcomports:i:0");
        sb.AppendLine("redirectsmartcards:i:" + (p.AllowSmartCards ? 1 : 0));
        sb.AppendLine("redirectclipboard:i:" + (p.ResolveAllowClipboard(settings) ? 1 : 0));
        sb.AppendLine("redirectposdevices:i:0");
        sb.AppendLine("autoreconnection enabled:i:1");
        sb.AppendLine("authentication level:i:" + authLevel);
        sb.AppendLine("enablecredsspsupport:i:1");
        sb.AppendLine("prompt for credentials:i:0");
        sb.AppendLine("negotiate security layer:i:1");
        sb.AppendLine("remoteapplicationmode:i:0");
        sb.AppendLine("alternate shell:s:");
        sb.AppendLine("shell working directory:s:");
        if (!string.IsNullOrWhiteSpace(p.GatewayHost) &&
            ConnectionEndpoint.TryParseGatewayAuthority(p.GatewayHost, out var gwEp, out _))
        {
            sb.AppendLine("gatewayhostname:s:" + gwEp.Address);
            sb.AppendLine("gatewayusagemethod:i:1");
            sb.AppendLine("gatewaycredentialssource:i:4");
            sb.AppendLine("gatewayprofileusagemethod:i:1");
        }
        else
        {
            sb.AppendLine("gatewayhostname:s:" + RdpFileText.SingleLine(p.GatewayHost));
            sb.AppendLine("gatewayusagemethod:i:" + (string.IsNullOrEmpty(p.GatewayHost) ? 0 : 1));
            sb.AppendLine("gatewaycredentialssource:i:4");
            sb.AppendLine("gatewayprofileusagemethod:i:" + (string.IsNullOrEmpty(p.GatewayHost) ? 0 : 1));
        }
        sb.AppendLine("promptcredentialonce:i:0");
        sb.AppendLine("use redirection server name:i:0");
        if (!string.IsNullOrEmpty(p.Username))
        {
            sb.AppendLine("username:s:" + RdpFileText.SingleLine(p.Username));
            sb.AppendLine("domain:s:");
        }

        if (p.AllowDrives)
        {
            sb.AppendLine("drivestoredirect:s:*");
            sb.AppendLine("redirectdrives:i:1");
        }
        else
        {
            sb.AppendLine("redirectdrives:i:0");
        }

        sb.AppendLine("pcb:s:");
        sb.AppendLine("disableremoteappcapscheck:i:1");
        return sb.ToString();
    }

    private static string FullAddress(RdpProfile p) => ConnectionEndpoint.FromProfile(p).Address;


    private const string TscServersKey = @"Software\Microsoft\Terminal Server Client\Servers";

    private static void RestoreCertPin(RdpProfile p)
    {
        var settings = SessionManager.Current.Payload?.Settings;
        if (p.ResolveSuppressCertWarnings(settings)) return;
        if (p.AllowUnverifiedServer) return;
        if (string.IsNullOrWhiteSpace(p.CertThumbprint)) return;

        try
        {
            byte[] hash = Convert.FromHexString(p.CertThumbprint.Trim());
            if (hash.Length == 0) return;
            using var key = Registry.CurrentUser.CreateSubKey($@"{TscServersKey}\{FullAddress(p)}");
            key?.SetValue("CertHash", hash, RegistryValueKind.Binary);
        }
        catch {}
    }

    public record PendingCertPinUpdate(string ProfileId, string ExpectedEndpointDigest, string CertThumbprint, DateTime TimestampUtc);
    private static readonly List<PendingCertPinUpdate> PendingCertUpdates = new();
    private static readonly object CertUpdatesLock = new();

    private static void SavePendingCertPinsToDisk()
    {
        lock (CertUpdatesLock)
        {
            try
            {
                if (PendingCertUpdates.Count == 0)
                {
                    if (File.Exists(AppPaths.PendingCertsPath))
                        File.Delete(AppPaths.PendingCertsPath);
                    return;
                }

                string? dir = Path.GetDirectoryName(AppPaths.PendingCertsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                byte[] plain = JsonSerializer.SerializeToUtf8Bytes(PendingCertUpdates);
                byte[] enc;
                try { enc = LocalDataProtection.Protect(plain); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain); }
                VaultCrypto.WriteBytesAtomic(enc, AppPaths.PendingCertsPath, keepBackup: false);
            }
            catch { }
        }
    }

    private static void LoadPendingCertPinsFromDisk()
    {
        lock (CertUpdatesLock)
        {
            try
            {
                if (!File.Exists(AppPaths.PendingCertsPath)) return;
                var info = new FileInfo(AppPaths.PendingCertsPath);
                if (info.Length > 1024 * 1024) { TryDelete(AppPaths.PendingCertsPath); return; }
                byte[] enc = File.ReadAllBytes(AppPaths.PendingCertsPath);
                byte[]? plain = LocalDataProtection.Unprotect(enc);
                if (plain == null)
                {
                    TryDelete(AppPaths.PendingCertsPath);
                    return;
                }
                List<PendingCertPinUpdate>? loaded;
                try { loaded = JsonSerializer.Deserialize<List<PendingCertPinUpdate>>(plain); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain); }
                if (loaded != null)
                {
                    foreach (var item in loaded)
                    {
                        if (!PendingCertUpdates.Any(x => x.ProfileId == item.ProfileId && string.Equals(x.ExpectedEndpointDigest, item.ExpectedEndpointDigest, StringComparison.OrdinalIgnoreCase)))
                        {
                            PendingCertUpdates.Add(item);
                        }
                    }
                }
            }
            catch { }
        }
    }

    public static void SnapshotActiveCertPins()
    {
        List<RdpProfile> activeProfiles;
        lock (Gate)
        {
            LiveSessions.RemoveAll(s => s.HasExited);
            activeProfiles = LiveSessions.Select(s => s.Profile).ToList();
        }

        if (activeProfiles.Count == 0) return;

        bool hasNew = false;
        lock (CertUpdatesLock)
        {
            LoadPendingCertPinsFromDisk();
            foreach (var p in activeProfiles)
            {
                if (p.AllowUnverifiedServer) continue;
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey($@"{TscServersKey}\{FullAddress(p)}");
                    if (key?.GetValue("CertHash") is byte[] b && b.Length > 0)
                    {
                        string seen = Convert.ToHexString(b);
                        if (!string.IsNullOrEmpty(seen) && !string.Equals(seen, p.CertThumbprint, StringComparison.OrdinalIgnoreCase))
                        {
                            string launchEp = LocalDataProtection.EndpointDigest(ConnectionEndpoint.FromProfile(p).ToString());
                            PendingCertUpdates.RemoveAll(u => u.ProfileId == p.Id);
                            PendingCertUpdates.Add(new PendingCertPinUpdate(p.Id, launchEp, seen, DateTime.UtcNow));
                            hasNew = true;
                        }
                    }
                }
                catch { }
            }

            if (hasNew)
            {
                SavePendingCertPinsToDisk();
            }
        }
    }

    public static void ApplyPendingCertUpdates(VaultPayload? payload)
    {
        if (payload?.Profiles == null) return;
        LoadPendingCertPinsFromDisk();

        var applied = new List<PendingCertPinUpdate>();
        lock (CertUpdatesLock)
        {
            if (PendingCertUpdates.Count == 0) return;
            foreach (var update in PendingCertUpdates)
            {
                var target = payload.Profiles.FirstOrDefault(x => x.Id == update.ProfileId);
                if (target != null)
                {
                    string targetEndpoint = LocalDataProtection.EndpointDigest(ConnectionEndpoint.FromProfile(target).ToString());
                    if (string.Equals(targetEndpoint, update.ExpectedEndpointDigest, StringComparison.OrdinalIgnoreCase))
                    {
                        target.CertThumbprint = update.CertThumbprint;
                        applied.Add(update);
                    }
                }
            }
        }

        if (applied.Count > 0)
        {
            bool saved = false;
            try
            {
                saved = SessionManager.Current.TrySave(out _);
            }
            catch { }

            if (saved)
            {
                lock (CertUpdatesLock)
                {
                    foreach (var app in applied)
                    {
                        PendingCertUpdates.Remove(app);
                    }
                    SavePendingCertPinsToDisk();
                }
            }
        }
    }

    private static void CaptureCertPin(RdpProfile p)
    {
        if (p.AllowUnverifiedServer) { RemoveCertPin(p); return; }

        string? seen = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{TscServersKey}\{FullAddress(p)}");
            if (key?.GetValue("CertHash") is byte[] b && b.Length > 0)
                seen = Convert.ToHexString(b);
        }
        catch { }

        RemoveCertPin(p);

        if (string.IsNullOrEmpty(seen)) return;
        if (string.Equals(seen, p.CertThumbprint, StringComparison.OrdinalIgnoreCase)) return;

        string thumb = seen;
        string launchEndpoint = ConnectionEndpoint.FromProfile(p).ToString();

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var mgr = SessionManager.Current;
                if (!mgr.IsUnlocked || mgr.Payload == null)
                {
                    lock (CertUpdatesLock)
                    {
                        PendingCertUpdates.RemoveAll(u => u.ProfileId == p.Id);
                        PendingCertUpdates.Add(new PendingCertPinUpdate(p.Id, LocalDataProtection.EndpointDigest(launchEndpoint), thumb, DateTime.UtcNow));
                        SavePendingCertPinsToDisk();
                    }
                    return;
                }

                var target = mgr.Payload.Profiles.FirstOrDefault(x => x.Id == p.Id);
                if (target == null) return;

                string currentEndpoint = ConnectionEndpoint.FromProfile(target).ToString();
                if (!string.Equals(currentEndpoint, launchEndpoint, StringComparison.OrdinalIgnoreCase))
                    return;

                string previousTarget = target.CertThumbprint;
                string previousLaunch = p.CertThumbprint;
                string? error = await mgr.SaveAsync(
                    () => { target.CertThumbprint = thumb; p.CertThumbprint = thumb; },
                    () => { target.CertThumbprint = previousTarget; p.CertThumbprint = previousLaunch; });
                if (error != null)
                {
                    lock (CertUpdatesLock)
                    {
                        PendingCertUpdates.RemoveAll(u => u.ProfileId == p.Id);
                        PendingCertUpdates.Add(new PendingCertPinUpdate(p.Id, LocalDataProtection.EndpointDigest(launchEndpoint), thumb, DateTime.UtcNow));
                        SavePendingCertPinsToDisk();
                    }
                }
            }
            catch { }
        });
    }

    private static void RemoveCertPin(RdpProfile p)
    {
        try
        {
            using var servers = Registry.CurrentUser.OpenSubKey(TscServersKey, writable: true);
            servers?.DeleteSubKeyTree(FullAddress(p), throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static IEnumerable<string> CredentialTargets(RdpProfile p)
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"TERMSRV/{p.Host}",
            $"TERMSRV/{FullAddress(p)}"
        };
        if (p.Port != 3389)
        {
            targets.Add($"TERMSRV/{p.Host}:{p.Port}");
        }
        return targets;
    }


    private static class SessionCredentialCoordinator
    {
        private sealed class ActiveCred
        {
            public string Username { get; }
            public byte[] CredHash { get; }
            public HashSet<string> LeaseIds { get; } = new(StringComparer.Ordinal);

            public ActiveCred(string username, byte[] credHash, string initialLeaseId)
            {
                Username = username;
                CredHash = credHash;
                LeaseIds.Add(initialLeaseId);
            }
        }

        private static readonly Dictionary<string, ActiveCred> ActiveCredentials = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object CredLock = new();

        public enum CredentialAcquireResult
        {
            Success,
            Conflict,
            WriteFailed
        }

        public static CredentialAcquireResult Acquire(string target, string user, string password, out string leaseId)
        {
            leaseId = "";
            byte[]? inputHash = SHA256.HashData(Encoding.UTF8.GetBytes(user + "\0" + password));
            try
            {
                lock (CredLock)
                {
                    if (ActiveCredentials.TryGetValue(target, out var active))
                    {
                        if (string.Equals(active.Username, user, StringComparison.Ordinal) &&
                            CryptographicOperations.FixedTimeEquals(active.CredHash, inputHash))
                        {
                            string newLease = Guid.NewGuid().ToString("N");
                            active.LeaseIds.Add(newLease);
                            leaseId = newLease;
                            return CredentialAcquireResult.Success;
                        }

                        return CredentialAcquireResult.Conflict;
                    }

                    if (WriteSessionCredential(target, user, password))
                    {
                        string newLease = Guid.NewGuid().ToString("N");
                        ActiveCredentials[target] = new ActiveCred(user, inputHash, newLease);
                        leaseId = newLease;
                        inputHash = null;
                        return CredentialAcquireResult.Success;
                    }
                    return CredentialAcquireResult.WriteFailed;
                }
            }
            finally
            {
                if (inputHash != null)
                {
                    CryptographicOperations.ZeroMemory(inputHash);
                }
            }
        }

        public static void Release(string target, string leaseId)
        {
            if (string.IsNullOrEmpty(leaseId)) return;
            lock (CredLock)
            {
                if (ActiveCredentials.TryGetValue(target, out var active))
                {
                    active.LeaseIds.Remove(leaseId);
                    if (active.LeaseIds.Count == 0)
                    {
                        CryptographicOperations.ZeroMemory(active.CredHash);
                        ActiveCredentials.Remove(target);
                        DeleteCredential(target);
                    }
                }
                else
                {
                    DeleteCredential(target);
                }
            }
        }

        public static void PurgeAll()
        {
            lock (CredLock)
            {
                foreach (var (target, active) in ActiveCredentials)
                {
                    CryptographicOperations.ZeroMemory(active.CredHash);
                    DeleteCredential(target);
                }
                ActiveCredentials.Clear();
            }
        }
    }


    private const int CRED_TYPE_GENERIC = 1;
    private const int CRED_PERSIST_SESSION = 1;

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
    private static extern bool CredWriteW(ref CREDENTIAL cred, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string target, int type, int reserved);

    private static bool WriteSessionCredential(string target, string user, string password)
    {
        byte[] blob = Encoding.Unicode.GetBytes(password);
        IntPtr blobPtr = Marshal.AllocHGlobal(blob.Length);
        IntPtr userPtr = Marshal.StringToHGlobalUni(user);
        IntPtr targetPtr = Marshal.StringToHGlobalUni(target);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var c = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = targetPtr,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPtr,
                Persist = CRED_PERSIST_SESSION,
                UserName = userPtr
            };
            return CredWriteW(ref c, 0);
        }
        catch { return false; }
        finally
        {
            try { for (int i = 0; i < blob.Length; i++) Marshal.WriteByte(blobPtr, i, 0); } catch { }
            Marshal.FreeHGlobal(blobPtr);
            Marshal.FreeHGlobal(userPtr);
            Marshal.FreeHGlobal(targetPtr);
            Array.Clear(blob);
        }
    }

    private static void DeleteCredential(string target)
    {
        try { CredDeleteW(target, CRED_TYPE_GENERIC, 0); } catch { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

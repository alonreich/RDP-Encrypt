# Connecting (Windows RdpLauncher and the shared pipeline)

Part of the RDP Vault developer docs. Start at [README.md](README.md).

## Connecting

```text
Pipeline (both platforms, each stage cancellable and skippable in the progress overlay):
  1. Active-session check (Windows): same host:port already in mstsc -> "Already connected" (Dialogs.ChooseAsync):
     Show session (default; restores + activates the mstsc window via SystemPromptFocus.RestoreAndActivate),
     Disconnect and reconnect, or Cancel. Disconnect and reconnect waits (max 10 s) for the old session's exit cleanup (ActiveSessionInfo.
     CleanupCompleted) before launching; that cleanup skips the CertHash capture/removal while another
     live session uses the same address.
  2-3. Wake then knock by default. With KnockBeforeWolWindows on, Windows knocks first and
  waits KnockDelaySeconds before sending wake packets. Android always wakes first. Each enabled stage
  runs once. Skip ends only the current countdown. Cancel stops the remaining sequence.
  4. Reachability probe / launch.
WindowsConnectionPreparation.cs sends the 102-byte wake packet to resolved IPv4/IPv6 addresses,
  IPv4 subnet broadcasts, 255.255.255.255 and any custom IPv4 address. Ports are WolPort, 7 and a
  non-default RDP port. The configured UDP port must succeed for the custom target if provided,
  otherwise for a resolved host address. Local UDP acceptance cannot confirm delivery or wake-up.
  The countdown after wake uses WolWaitSeconds. The knock always uses the connection host.
Knock (IcmpKnock.cs): generated ICMP signatures use 97-223 bytes, excluding multiples of 16.
  Windows reports local ICMP errors and unreachable statuses. TCP uses one direct connection per
  resolved address on KnockTcpPort (default 7777), with an HTTP GET on connection and a 2500 ms
  deadline after lookup. Timeouts, TCP resets and refusals allow the sequence to continue because
  a router can record a knock without answering. The post-knock delay defaults to 2 seconds.
.rdp file: UTF-8 no BOM at %TEMP%\rdpv_{Id}_{launchGuid}.rdp (unique per launch, so an older session's exit
  cleanup can only delete its own file). full address host[:port] + server port; screen mode /
  desktopwidth / desktopheight / use multimon from profile + defaults (an explicit windowed resolution
  forces FullScreenOverride=Disabled; a portrait custom size stays portrait, only Android's RdpLauncher turns
  a portrait size landscape); redirectclipboard from profile/default; printers / smart cards
  per profile; redirectdrives + drivestoredirect:s:* only if AllowDrives; username (password NEVER;
  control characters stripped by RdpFileText.SingleLine, and the editor refuses them);
  gatewayhostname/usagemethod; enablecredsspsupport:i:1; negotiate security layer:i:1;
  prompt for credentials:i:0; autoreconnection enabled:i:1.
  authentication level: 0 when SuppressCertWarnings resolves true (DEFAULT since 2026-12, product decision
  2026-12-01: this app builds every .rdp from the user's own vault, so the warning is pure annoyance); 2 when
  the user turns checking on (globally or per profile): accepted thumbprints are pinned in the vault and
  pre-seeded into HKCU\...\Terminal Server Client\Servers\<host>\CertHash before launch. mstsc meaning: 0
  connect without warning, 1 refuse unverified, 2 warn and let user choose. Existing vaults are switched to
  SuppressCertWarnings=true ONCE at the first unlock (VaultSettings.CertWarningDefaultApplied marks it; new
  vaults write it at creation), with a status line saying where to turn it back on.
  .rdp file warning (April 2026 update, CVE-2026-26151, KB5083769/KB5082142; "Caution: Unknown remote
  connection" on every unsigned .rdp): no per-user switch exists. Every launch writes
  HKCU\Software\Microsoft\Terminal Server Client RdpLaunchConsentAccepted=1 (community-reported consent
  flag, harmless if ignored; no setting). The PC-wide fix is
  HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services\Client RedirectionWarningDialogVersion=1
  (DWORD; restores the pre-April behaviour). RdpFileWarning.cs reads it (no admin) and Settings >
  Connections offers "Turn off the warning on this PC" / "Turn the Windows warning back on", which
  runs %SystemRoot%\System32\reg.exe with Verb=runas and fixed arguments (one UAC prompt, user-initiated,
  nothing else elevated; owned by the Settings window via ErrorDialogParentHandle so it opens in front). Community-sourced, not Microsoft-documented; Microsoft may remove it. Signing each
  .rdp (rdpsign + trusted publisher) was rejected: the trust step needs HKLM policy too.
Session credential: CredWriteW GENERIC, TERMSRV/{Host} plus TERMSRV/{Host}:{Port} (and full address)
  when non-default, UTF-16LE blob, CRED_PERSIST_SESSION, reference-counted by
  SessionCredentialCoordinator. A target held by another session with DIFFERENT credentials aborts the
  launch before mstsc starts (Conflict / WriteFailed release all leases and delete the temp .rdp).
Launch: Process.Start(System32\mstsc.exe "<temp .rdp>"); exit is awaited asynchronously; on exit: capture
  any new CertHash into the profile pin, delete temp .rdp, release credentials, sweep, SessionEnded.
  ProbeRdpConnectionAsync returns Connected / RemoteDesktopClosed / HostUnreachable (12 s TCP) and THROWS
  on cancellation; RD Gateway and shortcut launches instead watch the mstsc process for 10 s
  (RdpLauncher.WatchStartupAsync, MainWindow.StartupWatchSeconds) and show "Connection failed" if it closes;
  a shortcut launch minimises the vault at once but stays busy until the watch ends.
  Cancel closes the mstsc just opened and shows a neutral status (LaunchCancelled, not LaunchFailed).
Cert pins while locked: captured pins wait in pending_certs.dat (DPAPI CurrentUser + entropy,
  endpoints stored only as SHA-256 digests, written atomically) and are applied after the next unlock;
  they leave disk only once the vault save succeeded. Files in the pre-2026-11-07 format are discarded.
```

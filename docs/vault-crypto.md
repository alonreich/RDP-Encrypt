# Vault cryptography and file format

Part of the RDP Vault developer docs. Start at [README.md](README.md).

## Cryptography and vault format (exact, do not weaken)

```text
KDF        : Argon2id (Isopoh Argon2Type.HybridAddressing, Argon2Version.Nineteen = v1.3), 32-byte salt
             (re-salted on every password change), 65536 KiB, t=3, 4 lanes/threads, 32-byte output.
             Derived keys and the UTF-8 secret copy are zeroed; the Argon2 instance is disposed.
             Older vaults keep their own Kdf block (e.g. 256 MiB / t=5) until the next password change,
             which installs a new Kdf block (fresh salt + the current 64 MiB / t=3 / 4 lanes).
Cipher     : AES-256-GCM, fresh 12-byte nonce per seal, 16-byte tag appended (AesGcm needs tag size 16).
Hierarchy  : password     -Argon2id(Kdf)--------------> passwordKey -GCM-> Wrap      (masterKey)
             RecoveryCode -Argon2id(RecoverySalt, 64 MiB/t3)-> recoveryKey -GCM-> Recovery
             TPM signature-Argon2id(Kdf.Salt, 64 MiB/t2)-> tpmKey -GCM-> Seals[i].TpmBlob
             payload JSON -GCM(masterKey)------------> Data
Recovery Code: 256 bits as 52 Crockford-Base32 chars, 13 groups of 4 (no I L O U). Normalised (case,
             dashes, spaces ignored; I/L->1, O->0, U->V) before Argon2id. Shown once; wraps the same
             masterKey so it survives password changes. Until acknowledged it is kept in
             VaultPayload.PendingRecoveryCode so a lock / crash cannot lose it.
Windows Hello seal: MachineId = first 8 bytes SHA-256("{MachineName}|{UserDomain}|{UserName}");
             KeyCredential.RequestSignAsync("RDPVault::QuickUnlock::v2::<MachineId>"). Enrollment signs
             TWICE and test-unseals; a non-deterministic (PSS/ECDSA) signature is refused, because a
             seal that can never open again is worse than none.
Password change: re-salts the KDF AND wipes ALL seals (treated as possible compromise); every device
             re-enrols. Android also deletes the hardware keys, but only after the new file is on disk.

vault.rdpv (UTF-8 JSON, minified, V=2):
  { "V":2, "Kdf":{Salt,Mem,Iter,Lanes}, "Wrap":{Nonce,Ct}, "Recovery":{Nonce,Ct}, "RecoverySalt":"",
    "Seals":[{MachineId,TpmBlob "<nonce>:<ct>",KeyId}],
    "Policy":{SelfDestructEnabled false, MaxAttempts 25 (5-500), WindowMinutes 60 (1-10080),
              ThrottleEnabled true},
    "Fails":{Count,FirstFailUtc,LastFailUtc}, "Data":{Nonce,Ct} }
  Policy and Fails are DELIBERATELY plaintext: readable while locked, no secrets, and an attacker cannot
  reset the counter without editing the very file under attack. V=1 vaults load and are rewritten as V=2.
Payload: { Profiles:[RdpProfile], Settings:VaultSettings, PendingRecoveryCode }
  RdpProfile: Id (Guid "N"), Name, Host, Port 3389, Username, Password (VaultMemoryGuard-protected in
    memory), GatewayHost, FullScreen, Width/Height, ResolutionPreset (InheritGlobal), SmartSizing,
    UseMultiMon, AllowClipboard true, AllowDrives/Printers/SmartCards false, AllowUnverifiedServer false
    (derived on save = SuppressCertWarningsOverride Enabled; only disables certificate pinning),
    CertThumbprint (mstsc pin), AndroidCertFingerprint (FreeRDP SHA-256 pin of the target PC; a different
    hash), AndroidGatewayCertFingerprint (FreeRDP pin of the RD Gateway's own certificate; cleared by both
    editors when GatewayHost changes),
    Notes, overrides (TriStateOverride InheritGlobal/Enabled/Disabled): SuppressCertWarnings,
    FullScreen, MultiMon, AllowClipboard, SmartSizing;
    WOL: EnableWol, WolMacAddress (normalised XX:XX:XX:XX:XX:XX), WolBroadcastIp 255.255.255.255,
    WolPort 9, WolWaitSeconds RdpProfile.DefaultWolWaitSeconds = 25 (0-300; both editors use the constant);
    knock: EnableIcmpKnock, KnockProtocol "ICMP"|"TCP", KnockTcpPort 7777, KnockDelaySeconds 2,
    IcmpKnockSignature, KnockBeforeWolWindows (false if missing, ignored on Android). Changing host/port clears both certificate pins.
  VaultSettings: LockMinutes 60 (Windows auto-lock; 0 = never), LockMinutesAndroid -1 (Android auto-lock;
    -1 = not set yet, ResolveAndroidLockMinutes falls back to LockMinutes; Android new vaults write 1),
    LockImmediatelyOnBackground false (Android new vaults write true), KillSessionsOnUsbRemoval true,
    SuppressCertWarnings true, CertWarningDefaultApplied, AfterConnect Minimize,
    DefaultFullScreen true, DefaultUseMultiMon true, DefaultAllowClipboard true
    (property default for old vaults; every new vault writes false),
    DefaultResolution 1920x1080 (+ DefaultWidth/Height, always set together via ApplyDefaultResolution;
    edited on both platforms), DefaultSmartSizing false, DeepSweep false, SweepScope OwnHostsOnly,
    WarnIfDriveNotEncrypted false.
Errors: Wrap tag failure -> WrongPasswordException ("Wrong password.", subclass of IOException);
  Data/JSON failure, or a Wrap / Recovery blob whose nonce is not 12 bytes or whose ciphertext is not 48
  bytes (checked before Argon2) -> plain InvalidDataException, one sentence pointing at the .bak. ONLY
  WrongPasswordException counts as a failed unlock (throttle / self-destruct) on both platforms: a correct
  password on a damaged vault must never move the counter (self-destruct would shred the .bak too).

Save (VaultCrypto.Save / WriteBytesAtomic):
  - Validated reads and successful writes retain a SHA-256 digest of the encrypted file in memory.
    Saves and counter writes compare it before backup and replacement. A mismatch or missing file stops
    the save. This is an optimistic check, not an OS lock against concurrent external writers.
  - Serialized vaults over 16 MB are rejected before writing. Windows and Android check format versions on load.
  - The whole mutate-seal-write runs under SaveLock with a private copy of the master key; an all-zero
    copy (vault locked mid-save) aborts with nothing written.
  - All-or-nothing: on failure V, Kdf.Salt, Wrap, Recovery, RecoverySalt, Seals, Data and
    PendingRecoveryCode are restored, and a new Recovery Code is handed out only after it is on disk.
  - Write: temp file (vault + ".tmp") with FileOptions.WriteThrough + Flush(true); current vault copied
    durably to ".bak.tmp" and moved over ".bak" (a failed copy deletes .bak.tmp and keeps the old .bak);
    File.Move(tmp -> vault, overwrite). Up to 3 attempts on IOException (50·n ms).
    There is always one previous good copy.
  - Android import / restore use the same WriteBytesAtomic; picked files are read with a 16 MB cap and
    must parse as a VaultFile (VaultValidation) before anything is overwritten.
```

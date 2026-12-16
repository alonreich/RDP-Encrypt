# Windows UI

Part of the RDP Vault developer docs. Start at [README.md](README.md).

## Windows UI

```text
Theme (dark): every color is a SolidColorBrush resource in App.axaml (BgBrush #0E0E10, PanelBrush #141417,
  CardBrush #121215, PanelBorderBrush #2E2E35 (decorative only), InputBorderBrush #6B6B75 (>= 3:1 on bg and
  panels, WCAG 1.4.11), FocusBrush #3A8FE0 (2 px focus border), AccentBrush #005FB8, OkBrush #2FBF71, WarnBrush
  #E8A030, DangerBrush #B80000 (button fill ONLY, ~2.8:1 as text), ErrorTextBrush #FF6B6B, hover/pressed brushes,
  InfoBarBg/InfoBarBorder (update bar), WarnBarBg/WarnBarBorder (warning bar), ScrimBrush (overlay backdrop)).
  No Windows .axaml holds a literal "#RRGGBB" (UiConsistencyTests); Setup / Uninstall windows size to their
  content (SizeToContent, ScrollViewer, not Topmost).

  XAML uses {DynamicResource}; code uses UiPalette.Get(key). Button / Accent / Danger / DangerQuiet / Link and the
  TextBox / ComboBox / NumericUpDown / CheckBox styles live ONLY in App.axaml; windows override Padding only;
  never set a control color in code. High contrast: UiPalette.ApplyHighContrastIfOn (SPI_GETHIGHCONTRAST)
  replaces the brushes with GetSysColor values and picks the Light/Dark variant from the window color.
  Android mirrors the same keys in RDPVault.Android\App.axaml (+ InputBgBrush, SecondaryButtonBrush, ScrimBrush)
  and MainView.ThemeBrush(key). Captions are sentence case (the "RDP VAULT" wordmark is the only all-caps text).
MainWindow (only persistent window): LockedPanel (password, Hello button, "I forgot my master password",
  first-run panel when no vault) / MainPanel (search over Name/Host/Username/Notes with an inline clear
  button, connection cards with "host:port · user", Connect / Edit / ⋯ (MenuFlyout: Duplicate, Create desktop
  shortcut, Delete); the card's right-click ContextMenu offers Connect / Edit / Duplicate / shortcut / Delete.
  Duplicate opens ProfileEditorWindow.ForDuplicate (new Id, " (copy)", no password, no cert pins). The selected
  card shows a 2 px FocusBrush border (Border.card style). Keys: Enter or double-click connects, F2 edits,
  Delete deletes (confirmed), Ctrl+N adds, Ctrl+F searches, Enter in the search box connects the top match,
  Down moves into the list, Esc clears the search, Ctrl+L locks. RefreshProfiles(selectId) keeps the selection
  and scroll position; after a delete the next card is selected) / OverlayLaunch (progress, countdown, Cancel;
  on failure stays as "Connection failed" with plain-language reason, small "Details:" line from
  RdpLauncher.LastFailureDetails, Retry, "Edit connection" (edit, then reconnect after Save), Close; Esc cancels; the main panel is disabled while it shows; hiding it returns keyboard focus to the
  card that was connected). Add/Edit/Delete roll back in memory if the vault cannot be written. User text
  says "connection", never "profile". Every button's accessible name contains its visible label (WCAG 2.5.3;
  extra wording goes in AutomationProperties.HelpText).
  Status / error lines carry AutomationProperties.LiveSetting (errors Assertive, status Polite).
ProfileEditorWindow edits a CLONE (ApplyTo(target)); never changes Id; "Discard changes?" on
  Cancel/Esc/close when dirty; a failed validation expands Advanced and focuses the field. Fields: name
  (optional; empty = the host),
  host (no spaces), port 1-65535, permanently masked password, Notes, Advanced (RD Gateway, display mode
  incl. "Same as Settings" (index 0, keeps InheritGlobal; the start value for new connections, like Android), overrides, WOL, port knock (with both enabled, "Knock before Wake-on-LAN" changes the Windows order), local
  resources). Advanced opens by itself when the connection uses any of it (UsesAdvancedOptions). "Magic
  packet" means Wake-on-LAN only; the ICMP knock option is "ICMP (signature)". Resolution labels are the same
  on every screen of both apps ("1920 x 1080 (Full HD, recommended)", "2560 x 1440 (QHD)", ...).
SettingsWindow: tabs Security (auto-lock, Hello, password + Recovery Code, red Danger Zone with
  self-destruct) / Connections (after connecting, display incl. window size + shrink-to-fit, clipboard,
  warnings) / Privacy & Updates (trace cleaning, disk encryption, Backup with Back up + Restore, updates).
  Returns true only on
  Save; Hello / password / Recovery Code / Windows-warning actions say "Changes right away"; "Discard
  changes?" when a Save-able value changed; failed save restores Settings + Policy clones. Footer
  "Restore defaults" (confirm) only refills the controls; nothing is stored until Save. Self-destruct
  numbers are NumericUpDown (5-500, 1-10080) with an inline error. Window size is disabled while full
  screen is on (it only applies to windowed sessions), as is Shrink to fit; Use all monitors is disabled while
  full screen is off. Danger Zone and separators use theme tokens (DangerZoneBgBrush, DangerZoneBorderBrush,
  DangerHeadingBrush, SeparatorBrush; also in UiPalette high contrast). The USB-removal option is disabled on the
  installed copy. "Back up vault..." copies vault.rdpv (read under the writer queue, checked with
  VaultValidation.Read) to a separate local file the user picks. The export is flushed to a temporary sibling before replacement. "Restore from backup..." (next to it, DangerQuiet) reads a .rdpv
  (max VaultValidation.MaxFileBytes, VaultValidation.Read), checks it with VaultCrypto.Open and the backup's
  password (Dialogs.AskPasswordAsync), asks for typed RESTORE, then under the writer queue copies the vault
  to .before-restore and WriteBytesAtomic(keepBackup) the backup bytes inside SessionManager.ReplaceVault,
  which makes every later vault write fail (VaultReplacedMessage) until the lock, then locks. Last tab, size and
  position (if still on a screen) are kept in memory until the app exits. Every control has ToolTip.Tip and an accessible name.
Dialogs.cs: ConfirmAsync (danger: Cancel is default + focused; optional type-to-confirm), ChooseAsync
  (several choices + Cancel; closing the window = Cancel = -1), MessageAsync, CreateVaultAsync, ShowRecoveryCodeAsync (cannot be closed via title bar), AskRecoveryCodeAsync,
  ChangePasswordAsync (optional apply callback: the password is changed while the dialog stays open, and a
  failure such as a wrong current password shows inline without clearing the fields; the Recovery Code keeps
  working on both platforms). Every dialog window counts as activity for auto-lock (Touch on pointer / key).
  The type-to-confirm box has a visible caption. Every input has a persistent caption + accessible name. No password field has a

  reveal toggle anywhere. Recovery Code clipboard copies are cleared after 60 s.
XAML / WinRT gotchas: CheckBox has no TextWrapping (wrap a TextBlock); KeyCredentialManager.OpenAsync,
  KeyCredential.RequestSignAsync, RetrievePublicKey is synchronous; IBuffer in Windows.Storage.Streams;
  DispatcherTimer only on the UI thread; HWND via TopLevel.TryGetPlatformHandle()?.Handle.
```

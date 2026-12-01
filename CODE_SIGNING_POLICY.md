# Code signing policy

**Plan:** Windows releases will be signed through [SignPath.io](https://about.signpath.io), with a free certificate
from the [SignPath Foundation](https://signpath.org) open-source program.

> Status: not applied yet. Until SignPath signing is active, `RDPVault.exe` is published without an
> Authenticode signature, so Windows SmartScreen shows "Unknown publisher" on the first download.
> Every release is still protected end to end by the publisher-signed checksum file
> (`SHA256SUMS.txt.sig`), which the app checks before it installs any update.

## What is signed, and by whom

| File | Signature | Where the key lives |
| :--- | :--- | :--- |
| `RDPVault.exe` (Windows) | Authenticode, planned via SignPath Foundation | SignPath's hardware security module (never on GitHub or a PC) |
| `RDPVault.apk` (Android) | APK Signature Scheme v1/v2/v3 with key rotation | The project's own keystores, kept offline on the release PC |
| `SHA256SUMS.txt.sig` (both) | ECDSA P-256 release manifest | The project's own key, kept offline on the release PC |

- Releases are built from this public repository and published by the release PC with `build.cmd`. No signing key,
  keystore or password is stored on GitHub.
- Android does not use a public certificate authority: a phone trusts an update only when it is signed by the same key
  (or its rotation lineage) as the installed app, so the APK is always signed with the project's own key.
- Once SignPath is active, the Windows file is built by GitHub Actions from this repository and every signing request is
  approved by hand. SignPath requires one SignPath API token on GitHub for that; it is a service credential, not a
  signing key, and the private key never leaves SignPath.

## Team roles

| Role | Members |
| :--- | :--- |
| Committers and reviewers | The owner of this GitHub repository |
| Approvers (approve each signing request) | The owner of this GitHub repository |

All members use multi-factor authentication on GitHub and SignPath.

## Privacy

RDP Vault does not send information to other networked systems unless the user asks for it: update checks the user
allowed (GitHub), and the remote-desktop connections the user starts. Vaults never leave the device unless the user
exports or shares a backup.

## Licence

[MIT](LICENSE). Third-party components: [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).

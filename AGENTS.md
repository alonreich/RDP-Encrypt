# Instructions for coding agents (and humans)

`project_structure.txt` is the source of truth for this repository. Read SECTIONS 4, 5, 9, 10 and 11
before changing anything. The rules below are the ones most often missed.

## Changelog: required in the same commit as every code change

Every change to code (any file outside `docs/`, `*.md`, `project_structure.txt`, `LICENSE` and git config)
must add to the `## [Unreleased]` section of `docs/CHANGELOG.md`:

- `### What's new`: one plain-English line when users will notice the change. Say what changed and why it
  matters to them. No class names, file names or jargon. This text is shown inside the app and on the
  release page.
- `### Technical`: one line for developers (classes, files, formats, CI).

Bullets may wrap onto indented continuation lines. Never edit a released `## [X.Y.Z]` section except to
fix a typo, and never hand-edit `version.txt`: `developer_tools/Prepare-Release.ps1 -Version X.Y.Z` cuts
releases.

CI (`developer_tools/Test-ChangelogUpdated.ps1`) fails a push or pull request that changes code without
changing the Unreleased section. `[no-changelog]` opts out only if every commit in the push / PR carries
it, and only for pure formatting.

## Also in the same change set

- Update `project_structure.txt` and `README.md` for any behaviour change (SECTION 11, rule 1).
- Run `dotnet test RDPVault.Tests/RDPVault.Tests.csproj`.

## Never

- Store a signing key, keystore or password on GitHub (repository or Actions secrets) or inside the project
  folder. They live only in `..\Projects_Sensitive_Data\RDP_Encrypt\` on the release PC. Releases are built,
  signed and published from that PC by `build.cmd` (`dev_build.cmd` never touches git or GitHub); CI only
  builds and tests. Windows Authenticode signing is planned through SignPath Foundation (CODE_SIGNING_POLICY.md).
- Commit a signing key, keystore, password or the update-signing private key. Public keys go in
  `RDPVault/UpdateSigningKeys.txt`.
- Weaken the vault crypto, or reintroduce anything on the regression list in SECTION 11.

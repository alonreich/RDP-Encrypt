# RDP Encrypt: start here

Every person and AI agent starts on this page. It names the one doc for each job.

| You want to | Read |
|---|---|
| Know the rules for AI agents | `AGENTS.md` |
| Start a task (what to read first) | `docs/README.md` (hard rules + index), then only the `docs/` module for your task; always read the regression list in `docs/security-and-regressions.md`. |
| Hard rules and the full doc map | `docs/README.md` |
| See what changed | `docs/CHANGELOG.md` |
| Build, try, test, release | `dev.cmd` (try it), `dev_build.cmd` (local build), `build.cmd` (release: ask the user first), `developer_tools\Run_Tests.cmd` |
| Find private data (never in this folder) | `..\Projects_Sensitive_Data\RDP_Encrypt\` (its `README.md` lists every file) |

## Other docs

- `docs/android-architecture.md`: RDP Vault Android Companion Architecture
- `docs/android.md`: Android app
- `docs/build-and-release.md`: Stack, build, signing, CI and release
- `docs/connecting.md`: Connecting (Windows RdpLauncher and the shared pipeline)
- `docs/security-and-regressions.md`: Security model, rules and regressions
- `docs/vault-crypto.md`: Vault cryptography and file format
- `docs/windows-runtime.md`: Windows runtime flows and trace cleaning
- `docs/windows-ui.md`: Windows UI

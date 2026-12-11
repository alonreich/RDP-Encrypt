# RDP Encrypt: rules for AI agents

## This project

- **Entry doc:** `project_structure.txt` is the source of truth. It is long: read sections 4, 5, 9, 10 and 11 only as far as your task touches them, and always the regression list in section 11.
- **Changelog, user line:** top of `docs/CHANGELOG.md`, `## [Unreleased]`, `### What's new`. Shown inside the app and on the release page.
- **Changelog, technical line:** same section, `### Technical`. CI fails a push that changes code without changing this section; `[no-changelog]` is only for pure formatting.
- **Build and test:** `dotnet test RDPVault.Tests/RDPVault.Tests.csproj`
- Never edit a released `## [X.Y.Z]` section except for a typo, and never hand-edit `version.txt`: `developer_tools/Prepare-Release.ps1 -Version X.Y.Z` cuts releases.
- Signing keys, keystores, passwords and the update-signing private key live only in `..\Projects_Sensitive_Data\RDP_Encrypt\` on the release PC: never in this folder, on GitHub or in Actions secrets. Public keys go in `RDPVault/UpdateSigningKeys.txt`.
- Never weaken the vault crypto or bring back anything on the regression list in section 11.

<!-- shared:start (same text in every repository; edit it only in Sanitization/docs/agents/AGENTS.shared.md) -->
## The order of work (every task, every project)

1. **Look.** `git status -sb`. Files that were already changed belong to someone else: do not edit, revert or commit them unless the task needs it.
2. **Read little.** Open the entry doc named under "This project", then only the docs it points to for your task. Search big files instead of reading them whole. Do not re-read what you already have.
3. **Change the code.** Put no comments in it: what must be remembered goes into the docs.
4. **Docs and changelog, in the same change.** Correct every doc your change made wrong. Add to the top of the pending changelog section:
   - one plain-English line for users, if they will notice the change: what is better for them, no file names, no jargon. Users read it as "what is new" on the release page and in the in-app update.
   - one technical line for developers.
5. **Remove comments.** Run `.\developer_tools\Find_and_Remove_Comments.cmd` and read the list, then answer it: `"y" | .\developer_tools\Find_and_Remove_Comments.cmd`. It has no switches and looks only at uncommitted files. Line numbers have moved now: if (and only if) you edit a listed file again, read it again first.
6. **Build and test** with the command under "This project". If you must fix code, repeat 5 and 6.
7. **Check for leaks.** Run `.\developer_tools\Sanitize_Check.cmd` (about a second; it covers changed, staged and untracked files, unpushed commits and the commit identity). Judge every `LEAK` line:
   - real (a name, e-mail, PC, path, key or address of a real person or machine): replace it with an invented value. If it is already in a commit, stop and ask the user: that needs a history rewrite.
   - false alarm (a link, id, version, test value or update address the code needs): leave the code alone and add a line to `build/sanitize-allowlist.txt`.
   - not sure: ask the user.
8. **Commit and push, without asking,** once 4 to 7 are done and clean. One commit per finished change, only your own files (`git add -- <paths>`). `git fetch`, then push to `main`. Open a pull request only if `main` is protected. If the remote has commits you do not have, rebase only when your working tree is clean and there is no conflict; otherwise stop and report.

A change that touches only docs skips 5 and 6.

**Only when the user asks for it by name:** `.\build.cmd` (public release; use `.\dev_build.cmd` for a local build), deleting files, `git reset`, `restore`, `checkout --`, `clean`, `branch -D`, `push --force`, rewriting history, `ai-sanitize fix --all`.

**Never:** `--no-verify` or any other way around a hook or gate; a secret or real personal data in a file, test, doc, commit message or output; anything that costs money.

**End of task:** say what is done, what is pending and what you need from the user. Report a failed or skipped test as it is.
<!-- shared:end -->

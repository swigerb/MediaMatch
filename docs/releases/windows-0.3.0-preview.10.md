# Media Match 0.3.0-preview.10

**Private Windows 11 x64 test candidate toward 1.0.0. Not a stable release,
public release upload, Microsoft Store submission or native-UI sign-off.**

## Install and verify the candidate

Compare the supplied original-name installer, package, portable archive and source revision
before installing or testing. The SHA-256 values, sizes and build commit are
recorded after the candidate is built; until then, use only the values in the
exact coordinator handoff.

- `MediaMatch.Desktop-win-x64-preview-Setup.exe` SHA-256: recorded after the build
- Full nupkg SHA-256: recorded after the build
- `MediaMatch.Desktop-win-x64-preview-Portable.zip` SHA-256: recorded after the build
- Build commit: recorded after the build

Use disposable media and isolated settings. Do not reuse preview.9 hashes or
source evidence. Preview.10 retains the private, unsigned Velopack
test-candidate boundary; normal installs on a Windows 11 host need maintainer
consent for the unsigned installer.

This automated candidate is created as a GitHub **draft prerelease** without a signing step. The
installer remains `NotSigned`, so Windows Smart App Control or SmartScreen can block it. Draft
creation is not publication, signing approval, Microsoft Store submission, WinGet submission, or
native Windows 11 designer sign-off. The workflow refuses to replace an existing release or draft
and keeps candidate binaries inside one trusted job until the exact-asset private draft transfer.

Native acceptance is separate from source and build evidence. Candidate for native validation;
Preview.10 does not record a native Windows 11 sign-off or claim
that any issue is closed by this package.

## Changes in preview.10

- Uninstall no longer creates the default MediaMatch profile.
- Home load and clear actions now announce status once per phase with consistent, polite announcements.
- The CLI and in-app console now accept `help` and `help <command>` as aliases for `--help`; an unknown help target lists the valid commands.
- Match cancellation and history revert now recover focus instead of leaving keyboard or screen-reader navigation stranded.
- Repeat Copy destinations are now recognized as no-ops, while cancelled rows are not mislabeled and undo safety is preserved.
- Test coverage verifies that a reviewed Apply does not perform provider lookups.

## Focused local checks

Use disposable copies, not your library or only a backup.

1. Confirm the installed version and source identity supplied for this
   package. Compare all supplied SHA-256 values before running the installer.
2. Run `mediamatch --version` and compare the three version forms: the CLI
   reports `0.3.0-preview.10+<commit>`, the desktop About screen shows
   `v0.3.0-preview.10`, and the Logs & Diagnostics export shows
   `Application: 0.3.0-preview.10+<commit>`. Confirm that all three identify
   the same `0.3.0-preview.10` version core; the CLI and diagnostics retain the
   `+<commit>` source-build metadata, while About presents the concise form.
3. Start the desktop app with `MEDIAMATCH_SETTINGS_DIR` and
   `MEDIAMATCH_LOG_DIR` set to a disposable folder and confirm settings, cache
   and logs are written only there.
4. Candidate for native validation: In the desktop app, load and clear Home,
   cancel a match, and revert a history entry. Confirm each phase is announced
   once and keyboard or screen-reader focus returns to the expected control.
5. Candidate for native validation: Run `help` and `help rename` in the
   in-app console and in the CLI built from the same SHA. Confirm both forms
   show the expected help, and run `help nosuch` to confirm it lists the valid
   commands and exits 2.
6. Candidate for native validation: Apply a Copy plan, then repeat the same
   Copy apply onto the same destination. Confirm the repeated apply is a no-op
   and adds no new undo entry.
7. Candidate for native validation: Uninstall when no profile is present and
   confirm `%LOCALAPPDATA%\MediaMatch` is still absent afterward.

## Deliberate boundaries

This is not a 1.0.0 package, public release, public publication or Microsoft
Store submission. No issue closure, public updater, signing approval, Store
identity, WACK result or installer trust claim is implied.

## Known limitations

- #20, #23, #38, #45 (clean-machine RIDs) and #46 (Uno Linux/macOS) remain
  blocked on external prerequisites; see #132 for the deferred external gates.
- Native Windows 11 accessibility and the human walkthrough remain separate
  gates, tracked in #138.

See [Store readiness](../distribution/store-readiness.md) and
[Windows diagnostics](../../README.md#windows-startup-diagnostics).

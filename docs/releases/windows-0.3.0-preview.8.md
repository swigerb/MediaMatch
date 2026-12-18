# Media Match 0.3.0-preview.8

**Private Windows 11 x64 test candidate toward 1.0.0. Not a stable release,
public release upload, Microsoft Store submission or native-UI sign-off.**

## Install and verify the candidate

Compare the supplied installer, package, portable archive and source revision
before installing or testing. The SHA-256 values, sizes and build commit are
recorded after the candidate is built; until then, use only the values in the
exact coordinator handoff.

- Setup.exe SHA-256: recorded after the build
- Full nupkg SHA-256: recorded after the build
- Portable ZIP SHA-256: recorded after the build
- Build commit: recorded after the build

Use disposable media and isolated settings. Do not reuse preview.7 hashes or
source evidence. Preview.8 retains the private, unsigned Velopack
test-candidate boundary; normal installs on a Windows 11 host need maintainer
consent for the unsigned installer.

Native acceptance is separate from source and build evidence. Preview.8 is a
remediation candidate for the failures reproduced on preview.7; it does not
record a pass and does not claim that any issue is closed.

## Changes in preview.8

Remediation of the preview.7 acceptance failures and the Kobayashi r2 UX
review (#29, #35, #43, #44, #61):

- Main window and dialogs: the footer console label no longer clips; the Home
  lists stay reachable at the 520x640 minimum size with the console open; the
  Preset Editor and Expression Editor bodies scroll so the output folder row,
  filter radios and token catalog are reachable; validation errors wrap; the
  mode tabs stay legible at minimum width (#35, #44, #61).
- Accessibility: preset rows expose the preset name instead of a CLR type
  name, the inline conflict row's rename button has an accessible name, and
  the console navigation item opens through UI Automation selection or invoke
  (#44, #61).
- A second Ctrl+Shift+C closes the command console even when the console
  input has focus. Blank preset names are rejected. The rename preview shows
  the proposed file name first, with the folder as secondary text (#61).
- Rename review now uses one paired source/proposal scroller. Clean rows are
  preselected only at the high-confidence, warning-free threshold; uncertain,
  conflicting and skipped units stay explicit. Source and reviewed Ctrl+A,
  companion-unit selection and the final Apply action remain separate (#73).
- Native console output parity: `scan` and `match --detect-only` are labelled
  detection-only, `match` shows provider, title, episode and match identity,
  `--json`/`--format json` render the JSON envelope, and the status shows the
  real outcome and exit code. Help prose is no longer redacted (#43).
- Template validation rejects unbalanced braces such as `{n` in `--pattern`
  and in `config set movie_pattern`/`series_pattern` (#29).
- `mediamatch --version` reports the same preview version as the desktop app.
  The version is defined once in `Directory.Build.props`.
- Provider authentication failures (HTTP 401/403) are reported as errors with
  a nonzero exit code instead of a successful empty match.
- Unknown `--options` are rejected as unrecognized options (exit 2) instead of
  being treated as paths.

## Focused local checks

Use disposable copies, not your library or only a backup.

1. Confirm the installed version and source identity supplied for this
   package. Compare all supplied SHA-256 values before running the installer.
2. Run `mediamatch --version` and confirm it matches the desktop version.
3. Repeat the preview.7 UX capture (Dark, Light, High Contrast and the
   520x640 minimum size with the console open).
4. Run native console `scan`, `match`, `match --detect-only` and their
   `--json` forms. Confirm the identity lines, the JSON envelope and the exit
   status for a usage error.
5. Run `rename --pattern '{n' --dry-run` and `config set movie_pattern '{n'`.
   Confirm both exit 2 and nothing is stored or planned.
6. Run a command with an unknown option and confirm exit 2 with an
   unrecognized-option message.
7. With a deliberately invalid synthetic provider key, confirm `match --json`
   reports an authentication error and a nonzero exit code.
8. In Rename, verify paired rows stay aligned while scrolling at minimum and
   maximized widths. In the issue-73 703-physical-pixel viewport at 150%,
   confirm at least eight complete clean rows and no automatic file mutation.
   Capture Before/After for Light and Dark in minimum and maximized layouts.

## Deliberate boundaries

This is not a 1.0.0 package, public release, public publication or Microsoft
Store submission. No issue closure, merge, public updater, signing approval,
Store identity, WACK result or installer trust claim is implied.

Maintainer decisions recorded for this wave:

- Atomic per-plan rollback stays the 1.0 default; continue-on-error is a
  future opt-in that must exit nonzero (#34).
- Clone makes an independent no-clobber copy and never falls back to a hard
  link (#34).
- `match` keeps metadata lookup as its default; `scan` and
  `match --detect-only` are detection-only (#43).

## Known limitations

- #20, #23, #38, #45 (clean-machine RIDs) and #46 (Uno Linux/macOS) remain
  blocked on external prerequisites.
- Native Windows 11 accessibility and the human walkthrough remain separate
  gates.

See [Store readiness](../distribution/store-readiness.md) and
[Windows diagnostics](../../README.md#windows-startup-diagnostics).

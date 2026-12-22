# Media Match 0.3.0-preview.9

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

Use disposable media and isolated settings. Do not reuse preview.8 hashes or
source evidence. Preview.9 retains the private, unsigned Velopack
test-candidate boundary; normal installs on a Windows 11 host need maintainer
consent for the unsigned installer.

This automated candidate is created as a GitHub **draft prerelease** without a signing step. The
installer remains `NotSigned`, so Windows Smart App Control or SmartScreen can block it. Draft
creation is not publication, signing approval, Microsoft Store submission, WinGet submission, or
native Windows 11 designer sign-off. The workflow refuses to replace an existing release or draft
and keeps candidate binaries inside one trusted job until the exact-asset private draft transfer.

Native acceptance is separate from source and build evidence. Preview.9
carries the UX remediation and metadata pipeline work that landed after
preview.8; it does not record a native Windows 11 sign-off and does not claim
that any issue is closed by this package.

## Changes in preview.9

Workflow and UX remediation (the ux-audit epic, #69):

- Rename review: paired source/proposal rows, completed-row and batch-action
  states, one reviewed workflow state, a series picker in the episode browser,
  and Filter and Episodes panels that stay reachable at the minimum width.
- Settings, presets and editors: settings onboarding, immediately persisted
  preset edits with a confirmed delete, and a completed expression editor
  workflow with the active category selected.
- Tools: contextual diagnostics with safe export, a separated Test Plan, a
  MediaInfo inspector with screen-reader names, dated History sessions,
  distinct match candidates with provider-ID validation, and standardized media
  tool actions and handoffs.
- Shell and console: the Home shell is scoped to the active tool, the console
  and plan output are unified, and branding and keyboard shortcuts are
  standardized.
- Dialogs use centralized WinUI theming.

Multi-provider metadata pipeline (the metadata epic, #106):

- Unified metadata provider resolution with keyless lookups, resilient
  SQLite-backed caching and terminal-status cache lifetimes.
- Keyless anime providers, a hardened Wikidata movie provider, an optional
  OMDb provider with protected key storage and credential recovery, and a
  local IMDb index with accessible status announcements.
- Registry-driven datasource selection shared by the GUI and CLI, kind-scoped
  provider routing, stable provider identities and display names, provider
  attribution credits, and provider diagnostics.
- Telemetry that avoids private data and contains tag failures.
- `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` now isolate the desktop
  app profile as well as the CLI, so test runs do not need the real profile.
- Episode candidate automation identifiers are unique across providers, and
  malformed provider IDs are rejected without a network request.

## Focused local checks

Use disposable copies, not your library or only a backup.

1. Confirm the installed version and source identity supplied for this
   package. Compare all supplied SHA-256 values before running the installer.
2. Run `mediamatch --version` and compare the three version forms: the CLI
   reports `0.3.0-preview.9+<commit>`, the desktop About screen shows
   `v0.3.0-preview.9`, and the Logs & Diagnostics export shows
   `Application: 0.3.0-preview.9+<commit>`. Confirm that all three identify
   the same `0.3.0-preview.9` version core; the CLI and diagnostics retain the
   `+<commit>` source-build metadata, while About presents the concise form.
3. Start the desktop app with `MEDIAMATCH_SETTINGS_DIR` and
   `MEDIAMATCH_LOG_DIR` set to a disposable folder and confirm settings, cache
   and logs are written only there.
4. Repeat the native UX capture (Dark, Light, High Contrast and the 520x640
   minimum size with the console open).
5. Run a keyless TVMaze match, plan, apply and undo against disposable media.
6. Confirm a configured OMDb key makes OMDb appear in the Episodes datasource
   panel, and that unconfigured OMDb does not.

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

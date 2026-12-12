# MediaMatch 0.3.0-preview.1 for Windows 11

**Test prerelease — not a stable release.** This unsigned x64 Velopack `Setup.exe` is intended for local testing of the Windows 11 WinUI 3 app. It does not add CLI, Explorer shell extension, Linux, macOS, or Uno/WebAssembly functionality to the package.

- **Prerelease artifact:** `<<ARTIFACT_NAME>>`
- **Setup SHA-256:** `<<SETUP_SHA256>>`
- **Licensing:** Licensing is being clarified in [issue #33](https://github.com/swigerb/MediaMatch/issues/33). Do not infer a license from this prerelease or repository text.

## What to test

Use the WinUI 3 preview, preview the proposed names before applying them, and report crashes or unexpected file changes. Automatic matching can choose incorrect metadata; always review the preview.

## Targeted fixes

The following fixes are targeted for this prerelease and have not been confirmed as landed:

- **TODO [#5](https://github.com/swigerb/MediaMatch/issues/5):** Native GUI build and launch target.
- **TODO [#10](https://github.com/swigerb/MediaMatch/issues/10):** Keep rename destinations contained in the output root.
- **TODO [#11](https://github.com/swigerb/MediaMatch/issues/11):** Apply exactly the previewed names and selected rename action.
- **TODO [#12](https://github.com/swigerb/MediaMatch/issues/12):** Avoid overwriting or deleting pre-existing files.
- **TODO [#13](https://github.com/swigerb/MediaMatch/issues/13):** Keep Clear History from touching media files.
- **TODO [#14](https://github.com/swigerb/MediaMatch/issues/14):** Target undo operations at the selected session.
- **TODO [#16](https://github.com/swigerb/MediaMatch/issues/16):** Preserve unrelated settings and do not reset settings after read failures.
- **TODO [#19](https://github.com/swigerb/MediaMatch/issues/19):** P1 rename/settings-path safety target.
- **TODO [#25](https://github.com/swigerb/MediaMatch/issues/25):** Redact credentials from logs and configuration output.

## Stretch targets

- **TODO [#17](https://github.com/swigerb/MediaMatch/issues/17):** Effective configuration, pending confirmation.
- **TODO [#18](https://github.com/swigerb/MediaMatch/issues/18):** Wrong-season matching, pending confirmation.
- **TODO [#30](https://github.com/swigerb/MediaMatch/issues/30):** Collision preflight, pending confirmation.

## Known issues and gated features

- **#15 — Undo journal:** The undo journal is not durable across crashes.
- **#21 — Filename identity:** Automatic matching may not reliably identify filenames.
- **#23 — Subtitles:** Subtitle support is gated; do not treat subtitle discovery or download as a complete release feature.
- **#24 — Retries:** Provider retry behavior is gated; network failures may require another attempt.
- **#26 — Provider selection:** Provider selection remains a known issue.
- **#28 — Checksums:** Checksum features remain gated as a preview capability.
- **#29 — Templates and output roots:** Template/output-root behavior remains gated.
- **#31 — Offline metadata:** Offline metadata support remains gated or incomplete.
- **Automatic updates:** Automatic update checking and download are not implemented in the app.
- **Shell extension:** The Windows Explorer shell extension is excluded from this package.
- **CLI installer:** There is no installer route for the standalone CLI.
- **Uno/WebAssembly heads:** Linux, macOS, and WebAssembly/Uno builds are not included.
- **Licensing:** Public GitHub release publication is blocked until #33 is resolved.

## Install

1. Download `<<ARTIFACT_NAME>>` and verify it against `<<SETUP_SHA256>>` when the maintainer supplies that value.
2. Run the unsigned `Setup.exe`.
3. Windows SmartScreen may show a warning. If you trust the source and understand the warning, you may choose **More info** > **Run anyway**.

Velopack installs this test app per user under `%LOCALAPPDATA%\MediaMatch`.

## Uninstall

Open **Settings** > **Apps** > **Installed apps**, find MediaMatch, and choose **Uninstall**.

## Settings

Settings are stored at `%LOCALAPPDATA%\MediaMatch\settings.json`. API keys, if configured, use Windows DPAPI encryption. Undo journal data is stored separately at `%LOCALAPPDATA%\MediaMatch\undo.json`.

## Reporting problems

Report a problem with [a GitHub issue](https://github.com/swigerb/MediaMatch/issues/new). Include:

- Windows 11 build and architecture
- The prerelease artifact name
- Reproduction steps
- The proposed and applied names
- Whether files moved or changed
- Relevant app logs, with credentials and API keys removed

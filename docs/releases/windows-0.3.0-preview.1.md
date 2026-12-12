# MediaMatch 0.3.0-preview.1 for Windows 11

**Test prerelease — not a stable release.** This unsigned x64 Velopack `Setup.exe` is intended for local testing of the Windows 11 WinUI 3 app. It does not add CLI, Explorer shell extension, Linux, macOS, or Uno/WebAssembly functionality to the package.

- **Prerelease artifact:** `MediaMatch.Desktop-win-x64-preview-Setup.exe`
- **Setup SHA-256:** published alongside the release assets (the hash is recorded at publication)
- **Licensing:** MIT — see [LICENSE](../../LICENSE) (chosen 2026-12-12; at preview.1 staging the license was unresolved, [#33](https://github.com/swigerb/MediaMatch/issues/33)).

## What to test

Use the WinUI 3 preview, preview the proposed names before applying them, and report crashes or unexpected file changes. Automatic matching can choose incorrect metadata; always review the preview.

## Fixed in this prerelease

- [#5](https://github.com/swigerb/MediaMatch/issues/5): The GUI builds in Release x64 again, and the Release x64 GUI build is included in CI.
- [#10](https://github.com/swigerb/MediaMatch/issues/10): Rename destinations must stay contained in the output root. Traversal, rooted/device names, and reparse points are rejected.
- [#11](https://github.com/swigerb/MediaMatch/issues/11): The GUI applies exactly the reviewed plan and selected action for the checked rows.
- [#12](https://github.com/swigerb/MediaMatch/issues/12): Existing destinations are not overwritten. Rollback removes only files created by that operation.
- [#13](https://github.com/swigerb/MediaMatch/issues/13): Clear History removes records only and shows a confirmation explaining that files are not touched.
- [#14](https://github.com/swigerb/MediaMatch/issues/14): Undo targets the selected session by identity and reports per-entry results.
- [#16](https://github.com/swigerb/MediaMatch/issues/16): Settings updates preserve unrelated and unknown settings. Corrupt or unreadable settings are never overwritten with defaults.
- [#19](https://github.com/swigerb/MediaMatch/issues/19): TVDB `tvdb_id` mapping is handled in the rename/matching path.

## Partial fixes

- [#25](https://github.com/swigerb/MediaMatch/issues/25): HTTP logs and exceptions redact credentials. CLI `config` output is not yet redacted, but the CLI is not included in this package.
- [#17](https://github.com/swigerb/MediaMatch/issues/17): Provider keys saved in Settings take effect after restarting MediaMatch. The app shows an InfoBar explaining the restart requirement.
- [#29](https://github.com/swigerb/MediaMatch/issues/29): Default templates produce valid, contained, and idempotent destinations under the output root. Other template edge cases remain.
- [#26](https://github.com/swigerb/MediaMatch/issues/26): Provider selection is honored, and AniDB is skipped when it is not configured.
- [#30](https://github.com/swigerb/MediaMatch/issues/30): The GUI performs whole-plan collision preflight before changing files.
- [#15](https://github.com/swigerb/MediaMatch/issues/15): Undo is action-aware. Copy undo removes only the unchanged copy and keeps the original. Move undo refuses when the original path is occupied. The journal is still not durable across crashes.

## Mitigated

- [#18](https://github.com/swigerb/MediaMatch/issues/18): Every preview row starts unchecked and shows the matched title/year or SxxEyy plus provider ID. Nothing is applied without explicit review.
- [#20](https://github.com/swigerb/MediaMatch/issues/20): Hard Link, ReFS Clone, and Auto Clone are visible but disabled with **Unavailable in this preview (#20)**.

## Known issues and gated features

- **#15 — Undo journal:** The undo journal is still not durable across crashes.
- **#21 — Filename identity:** Automatic matching may still choose wrong metadata or misidentify filenames.
- **#23 — Subtitles:** Subtitle support is visibly labeled Preview and is not complete for release.
- **#24 — Retries:** Provider retry behavior remains gated; network failures may require another attempt.
- **#28 — Checksums:** Checksum features are visibly labeled Preview.
- **#29 — Templates and output roots:** Default templates are fixed, but edge cases remain gated.
- **#31 — Local NFO/XML and offline metadata:** This metadata path is visibly labeled Preview and remains incomplete.
- **Automatic updates:** Automatic update checking and download are not implemented in the app.
- **Shell extension:** The Windows Explorer shell extension is excluded from this package.
- **CLI installer:** There is no installer route for the standalone CLI.
- **Uno/WebAssembly heads:** Linux, macOS, and WebAssembly/Uno builds are not included.
- **Licensing (historical):** Public GitHub release publication was blocked until #33 was resolved. The license is now MIT.

2026-12-12: the maintainer has since chosen MIT (#33); see [LICENSE](../../LICENSE).

## Rename actions

- **Move:** Moves the source file to the reviewed destination.
- **Copy:** Creates a copy at the reviewed destination.
- **Symlink:** Creates a symlink; Windows Developer Mode or administrator access may be required.
- **Test:** Validates the plan and reports failures without changing files.

Hard Link, ReFS Clone, and Auto Clone are disabled in this preview.

## Install

1. Download `MediaMatch.Desktop-win-x64-preview-Setup.exe`.
2. Run the unsigned `Setup.exe`.
3. Windows may show a SmartScreen or other security warning for this unsigned installer. Whether to trust and run it is your own decision.

Velopack installs this test app per user under `%LOCALAPPDATA%\MediaMatch.Desktop`, using the `MediaMatch.Desktop` package identity (`packId MediaMatch.Desktop`).

## First-run workflow

1. Open **Settings**.
2. Enter a TMDb or TVDB API key, then choose **Save**.
3. Restart MediaMatch.
4. Open **Home**, choose **Add Files**, and match or preview the files.
5. Review each row and tick only the matches you want to apply.
6. Choose Move, Copy, Symlink, or Test, then choose **Apply**.

Without a provider key, files do not match and **Apply** remains disabled. A provider key is required for online matching.

## Residual risks

- The installer is unsigned and Windows may warn through SmartScreen or another security check. Whether to trust and run it is the user's own decision.
- The undo journal is not durable across crashes.
- OneDrive, cloud-placeholder, or symlinked folders may be refused if Windows reports a reparse point.
- Matching can still select wrong metadata. Review the matched title/year or season/episode and provider ID on every row.

## Uninstall

Open **Settings** > **Apps** > **Installed apps**, find MediaMatch, and choose **Uninstall**. This removes `%LOCALAPPDATA%\MediaMatch.Desktop` only.

Settings and the undo journal stay under `%LOCALAPPDATA%\MediaMatch\` (`settings.json` and `undo.json`) and are kept on uninstall (verified in a disposable test environment: pre-existing settings and undo files were unchanged after install and uninstall).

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

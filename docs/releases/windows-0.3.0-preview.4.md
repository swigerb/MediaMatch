# Media Match 0.3.0-preview.4

**Private Windows 11 x64 test candidate. Not a stable release or Microsoft Store submission.**

## Install and identify the candidate

Use the supplied `MediaMatch.Desktop-win-x64-preview-Setup.exe` and compare its
SHA-256 with the handoff for this exact build. The filename is shared with older
candidates. Preview.4 retains the `MediaMatch.Desktop` identity and upgrades
preview.3; the app displays **Media Match** and version `0.3.0-preview.4`.

This is a per-user Velopack installer with a branded splash/progress display,
not an MSI wizard. It is unsigned. Windows can display an unknown-publisher or
SmartScreen warning even though the maintainer saw none when installing
preview.3. Do not disable security policy or add certificate trust for this build.

The maintainer's successful preview.3 installation and startup remain valid
evidence for that earlier candidate only. Preview.4 installation and the native
checks below are not claimed complete by a successful build.

## Changes in this candidate

- Replace the two-arrow in-app titlebar glyph with the packaged M logo.
- Share file/folder drop extraction with deferral, batch deduplication, serialized
  imports and friendly empty-folder or failure messages.
- Preserve rollback/undo artifact ownership and validate settings with the real
  template engine. Migrate exact old shipped defaults, not custom patterns.
- Use configured media-specific patterns and roots in the CLI and portable
  preview. The CLI rejects mixed-root batches instead of guessing a destination.
- Preserve explicit CLI provider selections through saved reviewed plans;
  expose operation-scoped metadata-cache bypass and truthful cache clearing.
- Apply shared provider retry/deadline policy, reject unsafe identity matches,
  and make explicit datasource choices and legacy-preset recovery visible.
- Improve subtitle and checksum progress, cancellation and error feedback.
- Prepare a separate unsigned Store MSIX lane without the Velopack updater.
  Placeholder identities cannot pass reserved-product validation.

Custom templates that contain unsupported legacy tokens remain unchanged on
disk but must be corrected before saving settings. The preview identifies the
invalid token. This is intentional rather than silent rewriting.

## Focused local checks

Use disposable copies, not your library or only backup.

1. Confirm the footer version and the M mark in the taskbar and titlebar.
2. Drag a folder containing nested media and a `.txt` file from Explorer onto
   Source Files, then onto another Home area. Check counts, duplicate handling
   and the status for an empty/no-media folder.
3. Match a known movie or episode using a configured provider or a validated
   adjacent NFO/XML sidecar. Review each title/year or episode identity, then
   select rows and use Copy or Test before trying Move.
4. Check titlebar/dialog appearance in Light, Dark and High Contrast, at minimum
   window size, with keyboard focus and Narrator.
5. Exercise selected-session history, subtitle download and checksum verification
   on disposable fixtures before relying on those native workflows.

The Explorer drop failure has not been reproduced after event delivery:
automation stopped at a foreground-target safety check. Filesystem tests prove
discovery after extraction, not delivery of a real Explorer drag.

## Deliberate boundaries

- No public release upload or Store submission is implied.
- Exact provider-ID entry remains CLI-only. GUI recovery for unmatched or
  single-candidate rows is not included: its proposed action failed review
  because a companion-row selection could remove the primary video from the
  reviewed unit. The rejected code is not in this candidate; #34 remains open.
- The shell-extension package remains excluded. Native Explorer/registry and
  ReFS copy-on-write acceptance remain unverified.
- GUI Hard Link, ReFS Clone and Auto Clone choices remain gated. CLI NTFS hard
  links and independent clone-copy fallback are supported separately.
- Automatic update checks report unsupported. A future Store build uses
  Store-managed updates, not Velopack direct updates.
- Uno Linux/macOS/Web heads remain experimental; browser/build coverage does
  not replace native file-picker and accessibility acceptance.
- The owner's M-artwork rights attestation is recorded in
  [third-party notices](../../THIRD_PARTY_NOTICES.md); upstream license files
  remain byte-preserved.

See [Store readiness](../distribution/store-readiness.md) for the still-required
Media Match Partner Center product identity, listing, privacy policy, WACK and
architecture/runtime checks. Do not reuse PodWin's product name or Store ID.

Startup diagnostics remain under `%LOCALAPPDATA%\MediaMatch\logs`. See the
[README diagnostics guidance](../../README.md#windows-startup-diagnostics)
before sharing logs or dumps.

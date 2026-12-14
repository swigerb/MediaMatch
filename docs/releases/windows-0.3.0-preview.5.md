# Media Match 0.3.0-preview.5

**Private Windows 11 x64 test candidate toward 1.0.0. Not a stable release,
public release upload, or Microsoft Store submission.**

## Install and identify the candidate

Compare the supplied installer's SHA-256 with the handoff for this exact build.
`MediaMatch.Desktop-win-x64-preview-Setup.exe` is also the filename of older
candidates. Preview.5 retains the `MediaMatch.Desktop` identity and upgrades
preview.4. Check that the installed app shows `0.3.0-preview.5`.

This unsigned, per-user Velopack installer includes the .NET 11.0.1 and Windows
App SDK 2.7.0 runtime payloads. You do not need a developer SDK. An
unknown-publisher or SmartScreen warning is possible; do not disable security
policy or install certificate trust to bypass it.

The maintainer installed and launched preview.4. That evidence applies to the
older candidate, not to preview.5's console or matching workflows.

## Changes since preview.4

- Keyless TVMaze episode and Wikidata movie fallbacks provide metadata without
  copying a developer API key. Internet access and provider availability are
  still required. Configured providers and local NFO/XML metadata remain usable.
- The standalone CLI uses shared System.CommandLine definitions. `scan` detects
  filenames; `match` retrieves metadata unless you specify `--detect-only`.
  Provider-specific IDs, reviewed plans, JSON, cancellation and documented
  mNamer-style options use explicit validation.
- A native command pane uses in-process application services, not a terminal
  subprocess. Open it from **Command console** or Ctrl+Shift+C. GUI and console
  file mutations share a serialization boundary.
- Console activation uses the navigation control's semantic invocation event
  for pointer, keyboard and automation activation. Output supports progress,
  cancellation, history and redaction. These source capabilities still need
  installed Windows 11 accessibility and interaction acceptance.
- GUI identity recovery preserves the complete selected media unit, including
  companions. TVMaze and Wikidata appear in one-off matching and presets.
  The numeric GUI ID dialog excludes Wikidata QIDs; use the CLI for QID entry.
- Reviewed-plan apply can create an absent output root and journal owned
  directories for undo. File hashes and no-clobber checks protect reviewed
  source and destination data.
- .NET servicing, deterministic package pins and bundled license inventory
  include the shared command dependency. The Squad 2.0.0 development team
  includes Windows, WinUI, Fluent, Uno, review and QA specialists.

## Focused local checks

Use disposable copies, not your library or only backup.

1. Confirm the installed version, titlebar mark and startup diagnostics.
2. Add a known episode, such as a disposable `Breaking.Bad.S01E01.mkv`, and a
   known movie. With no provider keys configured, check the returned identity
   and provider. A synthetic fixture tests names and byte preservation, not
   media playback.
3. Review complete video/companion units. Start with Copy or Test; only then
   try Move and selected-session undo on disposable inputs.
4. Open the console with both its navigation item and keyboard shortcut. Try
   `--help`, a detector-only match and a reviewed-plan dry run. Check history,
   cancellation, page navigation, focus return and concurrent GUI actions.
5. Check Light, Dark, High Contrast, minimum window size, keyboard navigation
   and Narrator. Builds and hosted Windows Server captures are not Windows 11
   accessibility sign-off.

## Deliberate boundaries

Native console apply requires a saved reviewed plan; unattended apply also
requires `--yes`. Unsupported native options return usage errors rather than
silently changing their meaning. See the
[command parity document](../cli-command-parity.md) for the supported and
explicitly rejected options. The standalone CLI has a separate distribution
and needs the matching .NET runtime when installed from framework-dependent
archives.

Linux/macOS native file and folder picker-to-preview checks and the browser
picker smoke passed on the preceding integrated source. These narrow checks
do not certify the new native console, full cross-platform rename workflows,
or accessibility. Uno apply remains gated.

Windows 11 native acceptance, ReFS copy-on-write, credentialed subtitle quota
testing, Explorer shell-extension acceptance, and Store identity/listing/WACK
remain separate gates. Windows App SDK 2.7.2 is unavailable from the approved
package feed; this candidate does not bypass that feed. No issue closure,
merge, public publication, automatic updater support, or Store submission is
implied by this installer.

See [Store readiness](../distribution/store-readiness.md) and the
[README diagnostics guidance](../../README.md#windows-startup-diagnostics).

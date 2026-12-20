# Candidate V native retest delta

This document applies the existing
[Candidate U native retest runbook](candidate-u-native-retest-runbook.md) to
Candidate V on two disposable Windows 11 PCs. It does not replace the U runbook,
and it makes no hosted or native acceptance claim.

Candidate V is the re-cut 1.0.0 candidate from
`swigerb-integration-1-1` and PR #215. The coordinator freezes one source SHA
and one tree for both architectures before testing; do not infer the build from
the PR title or a package label.

## Identity substitutions

Replace every Candidate U identity with these Candidate V values:

| Field | Candidate V |
|---|---|
| Candidate | V |
| Source SHA | `<V>` |
| Tree Hash | `<V tree>` |
| Product version | `1.0.0+<V>` |
| PR | #215 |
| x64 Setup | `MediaMatch.Desktop-win-x64-Setup.exe` |
| x64 channel | `win-x64` |
| ARM64 Setup | `MediaMatch.Desktop-win-arm64-Setup.exe` |
| ARM64 channel | `win-arm64` |
| Package ID | `MediaMatch.Desktop` |
| x64 Setup SHA-256 | `<x64 Setup SHA-256>` |
| ARM64 Setup SHA-256 | `<arm64 Setup SHA-256>` |

Do not invent `<V>`, `<V tree>`, or either Setup SHA-256. If the coordinator
handoff is missing a value, mark identity verification BLOCKED and stop.

The result must be bound to the SHA-256 of the Setup actually installed. A
release-workflow artifact only counts after the source, tree, package identity,
and installer hash are reconciled by the U runbook's `IDENTITY-POST` procedure.

## PC-X64

Apply U runbook sections 2 (Ground rules), 3.1 (Candidate identity), and 3.3
(Isolated profile setup) unchanged, substituting the Candidate V values above.
For the x64 build, section 3.2 may be satisfied by the coordinator-published
release-workflow artifact reconciled by U section 3.4 (`IDENTITY-POST`) or by a
Route A build made on an x64 PC from exact `<V>`.

Use the whole U runbook unchanged, substituting the Candidate V identity and
asset names above. Keep the U test IDs, procedures, PASS/FAIL criteria, evidence
rules, and the preview.9 upgrade procedure U-UP:

- U-UP: preview.9 channel `win-x64-preview` upgrades to Candidate V
  `win-x64`; do not substitute an ARM64 preview.
- U-68, U-39, U-NAR, U-FR, U-D, T17, T0, and every U test named in the U
  runbook remain unchanged.
- T17 tests the x64 package's profile and uninstall behavior.
- T17, U-UP, U-D, T4/F-07, T0, and `IDENTITY-POST` remain the
  identity-sensitive reruns required if a release-workflow installer differs
  from the locally or natively tested x64 Setup.

After the unchanged U retest, run these Candidate V wave retests.

### V-190: same-file identity

Prepare the same underlying file and reach it through at least:

1. a case-only spelling difference;
2. an 8.3 short name;
3. a `\\?\` extended path;
4. a `subst` drive-letter alias;
5. a directory junction or symlink.

Run no-op and mutating no-clobber checks through review, Apply, journal, and
undo paths. The expected result is:

- every alias identifies the same file;
- a no-op stays a no-op;
- no file is clobbered;
- no unsafe or duplicate journal entry is created;
- a different file with a similar name is not considered the same file.

`PASS` requires all alias paths and the similar-name negative control to behave
as above. A provider, alias, or platform capability that cannot be created is
`BLOCKED`, not PASS.

### V-191: focus recovery

Retest the Match-cancel and History-revert follow-ups from #191 and PR #207.
Do not reduce this to a source-text or unit-test result. Use the installed
`<V>` Setup for every step; keep the U section 3.3 isolated settings and log
profile unchanged. Do not use PR #207's historical head or launch profile.

For the installed-build History failure setup:

1. Use the U section 3.3 disposable profile and start the installed app from a
   shell that inherited its `MEDIAMATCH_SETTINGS_DIR` and
   `MEDIAMATCH_LOG_DIR` values.
2. Apply a search filter and successfully revert one session.
3. Without navigating away, select a second filtered session.
4. Start a new, separate, non-elevated PowerShell process. Print
   `$env:MEDIAMATCH_SETTINGS_DIR` first. The printed directory must be the
   exact U section 3.3 isolated settings directory; otherwise the setup is
   invalid. Hold that directory's undo journal lock:

   ```powershell
   $env:MEDIAMATCH_SETTINGS_DIR
   $lockPath = Join-Path $env:MEDIAMATCH_SETTINGS_DIR 'undo.json.lock'
   Write-Host "Holding $lockPath"
   $lock = [System.IO.File]::Open(
       $lockPath,
       [System.IO.FileMode]::OpenOrCreate,
       [System.IO.FileAccess]::ReadWrite,
       [System.IO.FileShare]::None)
   try {
       Write-Host "Confirm Revert, then press Enter only after the error appears."
       [void][Console]::ReadLine()
   } finally {
       $lock.Dispose()
   }
   ```

5. Invoke Revert while the lock is held. Keep it held until the visible
   `Revert error:` status appears or for at least 60 seconds. Release the lock
   after the observation. Treat a missing printed settings directory, or a
   lock path outside the U section 3.3 isolated settings directory, as an
   invalid setup.

PR #207 is a reference for the fallback order and stale-result rules, not the
build identity or launch profile.

For Match cancellation, verify final keyboard focus recovers to the affected
review row or its actionable review control after cancellation, never
`PART_BackButton` or `PART_PaneToggleButton`. User-moved-on focus must not be
stolen. Repeat in Light, Dark, and High Contrast, including 520x640 DIP layout.

For successful and failed History reverts, verify:

- two successive successes settle on the single `HistoryRevertResultToggle`
  with the current summary, even when the summaries are identical. Space
  expands and collapses the per-entry details without leaving the toggle;
- a failed revert retains a usable captured revert control or falls back to the
  remaining session row, History list, Revert action, or search box;
- stale success state is not used after a failure;
- title-bar `Back` and pane-toggle controls are never the final recovery target;
- Narrator speaks `Revert error: History is busy. Wait a moment, then try again.`
  without interruption. The private lock path belongs only in diagnostics;
- `Page` or `Frame` as a settled target is FAIL;
- the active search filter remains intact;
- keyboard and pointer initiation retain the appropriate focus visual.

The failure setup is the installed-build procedure above; #207 is a reference
for fallback order only. A missing native Narrator or focus observation is
`BLOCKED`, not PASS.

For a separate engineering check, run
`.\scripts\validation\Test-HistoryRevertFocus.ps1 -AppPath <absolute-path-to-unpacked-MediaMatch.App.exe>`
in PowerShell 7 with WinApp CLI and an interactive desktop. It uses synthetic
sessions and an isolated profile to exercise the result, timeout and deliberate
focus move to Export. It does not replace installed or speech evidence.

### V-131: Subtitle panel summary and progress status

Retest #209:

1. Start a local-index update. When queried between 10% milestones, Narrator
   must report the ProgressBar's exact current range value. Polite speech is
   restricted to phase start, 10% milestones, and 100% completion.
2. For SubtitlePanel success, partial-failure Warning, and all-failure Error
   download summaries, require the final summary InfoBar to be announced once
   with the matching severity and final downloaded result text. The ordinary
   status TextBlock must not repeat that summary.
3. Optional native UIA coverage for #131 item 2: verify the ProgressBar UIA
   range value and 10% index progress remain synchronized. Record this as PASS,
   BLOCKED, or FAIL; do not infer audio behavior from UIA.

### V-195: inline conflict UX

Retest #205 and #195. Create an existing destination with a valid media file,
review the plan, and select Apply.

PASS requires:

- exactly the shipped inline conflict row, not a separate File Conflict dialog;
- the visible recovery controls are `Edit filename`, `Choose folder`, and `Skip`;
- the controls have AutomationIds `EditConflictFileNameButton`,
  `ChooseConflictFolderButton`, and `SkipConflictButton`; `Choose folder` has
  the accessible name `Choose another destination folder`;
- no overwrite action is reachable;
- unresolved conflict state blocks Apply;
- keyboard focus and AutomationIds make all three recovery choices operable;
- Cancel or Skip leaves the source and existing destination unchanged.
  Capture the conflict row in Light, Dark, and High Contrast at 520x640 DIP;
  verify Narrator can read the row and the available recovery actions.

The dialog and its dead view model must remain absent. Native absence evidence
is recorded when the dialog cannot be opened and no dialog appears.

## PC-ARM64: Snapdragon Surface Laptop

The ARM64 PC must be native ARM64 Windows, not x64 emulation.

Apply U runbook sections 2 (Ground rules), 3.1 (Candidate identity), and 3.3
(Isolated profile setup) unchanged, substituting ARM64 Setup and channel names.
Before installation, preflight both `%LOCALAPPDATA%\MediaMatch` and
`%LOCALAPPDATA%\MediaMatch.Desktop`. If either exists on a real or undisposable
profile, STOP or use a clean disposable image; do not back up or merge it.
Do not uninstall x64 MediaMatch during the preflight. `Uninstall` is separate
from T17 and is a valid switch step only for a machine already running x64
MediaMatch. For PC-ARM64 evidence, the clean absent-profile T17 case requires a
pristine image with neither default path present; the synthetic seeded T17
case is run only on a reset disposable image by pre-seeding
`%LOCALAPPDATA%\MediaMatch` with synthetic sentinels as U section 3.3/T17
require. T17-absent and T17-seeded remain separate PASS cases.

Obtain the ARM64 Setup by one of these routes and reconcile it by U section 3.4
(`IDENTITY-POST`):

1. **Coordinator build:** use the exact ARM64 Setup and full NUPKG handed off
   on PR #215, with matching source `<V>`, tree `<V tree>`, and SHA-256 values.
2. **Route A x64-PC build:** build exact `<V>` on an x64 PC with
   `pack-windows.ps1 -RuntimeIdentifier win-arm64`, preserve the same
   `MediaMatch.Desktop` package identity and `<V>` source/tree, then hand that
   artifact to the ARM64 PC as the exact-build candidate. For Route A, U
   section 3.2 step 9 is substituted with the ARM64 Setup name
   `MediaMatch.Desktop-win-arm64-Setup.exe` and the `win-arm64` channel.

Do not use a script from any other revision or an arbitrary workflow artifact.
The ARM64 Setup actually installed must be the SHA-bound artifact reconciled in
the evidence and by `IDENTITY-POST`.

### ARM-ID: architecture and package identity

Record the Setup filename and exact `<arm64 Setup SHA-256>` before installation.
Verify:

1. the installed product version is `1.0.0+<V>`;
2. `Get-Content "$env:LOCALAPPDATA\MediaMatch.Desktop\current\sq.version"`
   contains channel `win-arm64`;
3. Task Manager > Details > Architecture shows `ARM64` for the running
   MediaMatch process, not `x64`;
4. require PowerShell 7 (`pwsh`). On the disposable image, install it with
   `winget install --id Microsoft.PowerShell -e` when it is absent. If that
   installation is unavailable, record ARM-ID as `BLOCKED`. Download the exact
   `<V>` script without cloning or using a local checkout:

   ```powershell
   $script = "$env:TEMP\Assert-WindowsPeArchitecture.ps1"
   Invoke-WebRequest `
     -Uri "https://raw.githubusercontent.com/swigerb/MediaMatch/<V>/scripts/release/Assert-WindowsPeArchitecture.ps1" `
     -OutFile $script
   Get-FileHash -Algorithm SHA256 $script
   pwsh -NoProfile -ExecutionPolicy Bypass -File $script `
     -Directory "$env:LOCALAPPDATA\MediaMatch.Desktop\current" `
     -RuntimeIdentifier win-arm64
   if ($LASTEXITCODE -ne 0) { 'ARM-ID FAIL' }
   ```

   Record the script download SHA-256 under
   `PC-ARM64/identity/` and save the `pwsh` output as evidence.

PASS requires the script to complete without incompatible PE findings and
the Task Manager process architecture to be `ARM64`. If `pwsh` 7 is absent,
the exact `<V>` script cannot be downloaded, or the script SHA-256 cannot be
recorded, ARM-ID is BLOCKED. Windows PowerShell 5.1 is not a substitute. If
script or process evidence is contradictory, ARM-ID is FAIL rather than PASS.
Optionally, right-click the Details column header and choose **Select columns**
then enable **Architecture**.

### ARM-SMOKE

Run these U runbook tests as an ARM64 subset. Required tests are marked first:

| Test | ARM64 requirement | Focus |
|---|---|---|
| T0 | Required | exact identity, Setup hash, product version |
| T1 | Required | clean first Home |
| T2 | Required | themes and layout |
| T4/F-07 | Required | Copy/Move/Test/undo and provider-call delta |
| T5 | Required | in-app console half required; terminal half optional and covered by ARM-CLI if run. Record `in-app PASS; terminal NOT RUN` when the terminal half is not run |
| T6 | Optional | ambiguous picker smoke |
| T7 | Required | repeat Copy/no-op and undo |
| T9/T10 | Required | Match cancel and History revert focus |
| T11 | Required | settings persistence |
| T12/U-NAR | Required | live-region UIA and human Narrator evidence |
| T13 | Optional | U T13 real Explorer drag-and-drop; BLOCKED unless a real physical Explorer drag is available |
| T14 | Optional | U T14 Narrator and UIA; UIA may be recorded separately, but audio or a verbatim maintainer/Narrator transcript is required |
| T16 | Optional | bounded console stream |
| U-B | Optional | console chord and 520x640 layout |
| U-68 | Optional | UIA cancellation repetition |
| U-FR | Required | separate onboarding and clean Home |
| U-39 | Optional | real Explorer folder drop; required only if a real physical drop is available |
| V-190 | Required | aliases, no-op, no clobber, negative control |
| V-191 | Required | native focus and Narrator recovery |
| V-131 | Optional | subtitle summary/live-region status and local-index progress; Narrator ownership is required |
| V-195 | Optional | inline conflict row, visible and accessible recovery controls, and unresolved-Apply block |
| T17 | Required | absent-profile and seeded-profile uninstall behavior |

U-UP does not apply because no ARM64 preview.9 package existed. U-UP evidence
must not be invented or substituted for ARM-ID or ARM-SMOKE.

ARM-SMOKE PASS requires the required rows to pass. Optional rows are BLOCKED or
NOT RUN if unavailable; they do not convert required failures into PASS.

U section 7 and "Evidence for the independent designer" apply to PC-ARM64 for
every ARM-SMOKE row that is run. Use the ARM64 identity block with channel
`win-arm64`, Setup name `MediaMatch.Desktop-win-arm64-Setup.exe` and its
SHA-256. For the ARM64 Kobayashi verdict, captures of T1, T2, U-FR, T9/T10 and
V-191 are required at 100% and 200% text scale in Light, Dark, Aquatic and
Desert at the default size, 520x640 DIP and maximized, with physical resolution
and DPI recorded. Preserve the required UIA excerpts and the redacted ZIP and
manifest for that same ARM64 evidence set.

### ARM-CLI

ARM-CLI is optional. If the hosted Cross-Platform Build run for `<V>` provides
the native `win-arm64` CLI artifact, smoke:

- `MediaMatch.CLI.exe --help`;
- `scan` on a disposable folder;
- `dry-run` on a reviewed plan;
- undo round trip.

Record a PASS only for native `win-arm64` CLI execution. Any PASS is additional
evidence only; it does not change the release-notes statement that `win-arm64`
and `linux-arm64` CLI builds are build-only.

## Evidence layout

Use separate evidence records for each PC:

```text
evidence/
  PC-X64/
    README.md
    observations.json
    identity/
      source.txt
      tree.txt
      x64-setup-sha256.txt
    screenshots/
    narrator/
    uia/
    redacted/
      evidence.zip
      manifest.sha256
  PC-ARM64/
    README.md
    observations.json
    identity/
      source.txt
      tree.txt
      arm64-setup-sha256.txt
    screenshots/
    narrator/
    uia/
    redacted/
      evidence.zip
      manifest.sha256
```

Each PC's `README.md` must include:

- Candidate V source SHA `<V>`;
- tree hash `<V tree>`;
- product version `1.0.0+<V>`;
- Setup filename;
- SHA-256 of the Setup actually installed;
- full NUPKG SHA-256 if available;
- Windows build and architecture;
- screen resolution and scale;
- exact test verdicts and evidence timestamps.

Record human Narrator evidence in a separate `narrator/` folder containing
audio or an exact verbatim maintainer/Narrator transcript with timestamps.
UIA observations do not prove speech.

A screenshot or audit run alone is not a sign-off. `NOT RUN` and `BLOCKED` are
not success.

## Exact-build verdict and D-Q8 gate

D-Q8 requires an explicit exact-build Kobayashi verdict per architecture.
Microsoft Scout's two-PC run may provide observations, but either of these
satisfies the independent sign-off gate:

1. a hosted UX-designer sign-off artifact whose `head_sha` and independent
   reviewer fields match the exact Candidate V architecture and build;
2. the maintainer-approved D-Q8 route with an explicit exact-build Kobayashi
   verdict.

Record `MISSING_SIGNOFF` as not signed off, never as success. A D-Q8 verdict
must name the architecture, source SHA, tree hash, Setup SHA-256, and report
date. Until each required verdict exists for the exact build, the release gate
is BLOCKED.

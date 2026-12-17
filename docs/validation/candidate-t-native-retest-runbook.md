# Candidate T native retest runbook

This is the executable native retest runbook for Microsoft Scout. It validates Candidate T on a separate Windows 11 PC while the maintainer watches. It follows the Candidate S terminology and finding layout:

- Candidate S report on branch `origin/docs/native-validation-s-20261217-public`: `docs/validation/2026-12-17-candidate-s/README.md`
- Machine-readable observations on that branch: `docs/validation/2026-12-17-candidate-s/observations.json`
- Candidate S source: `1d674fc83ee331791ecc4bfc86f12456489bf206`
- Candidate S native results: 12 PASS, 6 FAIL, 5 BLOCKED

This document is not independent designer sign-off, release approval or issue closure.

## 1. Purpose and scope

Candidate T is the live `swigerb-integration-1-0` integration tip after the merged fix wave, with the package product identity `0.3.0-preview.10`.

Do not copy a source SHA into this runbook. Before testing, the coordinator's handoff publishes the exact 40-character source SHA; Scout records that SHA and the package SHA-256 again in the evidence `README.md` identity block. Candidate T remains unverified until that exact source and package are retested.

The fix-wave findings and issue mapping are:

| Finding | Issue | Fix PR | Retest |
|---|---|---|---|
| F-01 | #179 | #182 | T17 |
| F-02 | #29 / #74 | #186 merged | T7, T2, T5a, T6 |
| F-03 | #167 D-27 | #183 | T12 |
| F-07 | #47 | #187 | F-07 provider counter |
| F-08 | #180 | #184 | T5 |
| F-09 | #181 / #167 D-36 | #185 | T9, T10 |

F-04, F-05, F-06 and F-10 remain unresolved or explicitly out of the fix wave. Scout must follow the exclusion section below.

## 2. Ground rules

1. Use a disposable Windows 11 image or approved guest. Never open a real media library, real profile or real account.
2. `%LOCALAPPDATA%\MediaMatch` is the default application profile; `%LOCALAPPDATA%\MediaMatch.Desktop` is the Velopack install root. Before installation, allow only existence and metadata checks of both paths. Never read, inspect the contents of, modify or delete either path when it belongs to a real user.
3. Before installation, preflight both default paths and stop if either exists. The sole exception is the T17 seeded case: only in that disposable image may Scout create `%LOCALAPPDATA%\MediaMatch` with synthetic sentinel files. Do not back up, merge or overwrite any other existing profile.
4. Use separate disposable directories for settings and logs. Each path must contain `MediaMatch` exactly once.
5. Set both environment variables in a non-elevated PowerShell session. Open a new shell after setting them and verify the values before Setup.exe.
6. Do not enter real API keys. A synthetic marker may be used only for redaction testing. The maintainer enters and owns any real-key test.
7. Do not change Defender, Smart App Control or SmartScreen. An unsigned candidate may show SmartScreen; mark BLOCKED and stop if policy prevents approval.
8. Evidence is local until redacted. Remove personal identifiers, user paths, raw logs, credentials, private journals and application binaries from public output.
9. A hang limit is 30 seconds for an action and 90 seconds before termination. At 90 seconds, capture UIA or a screenshot, record the exact process PID and working set, terminate only that PID, and stop unless the maintainer explicitly permits one retry.
10. For any failure or crash, capture the first visible error, process state, UIA state and redacted log lines. Do not retry until the maintainer says "go."
11. Scout drives the app. The maintainer controls verdicts and secrets. No agent merges, closes, labels, tags or publishes.

## 3. Build and install the exact source

### 3.1 Candidate identity

Before installing, create this identity block in the report:

```text
Candidate: T
Source SHA: <maintainer-recorded 40 hex>
Setup SHA-256: <64 hex>
Authenticode: <NotSigned expected>
ProductVersion: <after install>
Windows: <winver build>
Display: <resolution and scale>
Start UTC: <timestamp>
```

The source SHA must match `swigerb-integration-1-0` after any live merge. The package must be built from exactly that SHA.

### 3.2 Build and package

Reuse the Candidate S build and installation pattern:

1. Obtain the coordinator-published exact source SHA.
2. Do not fetch or add tags, releases or publication state.
3. Read `scripts/release/README.md` and `scripts/release/pack-windows.ps1`.
4. Run `git checkout --detach <sha>` before packaging. The script compares `HEAD` with `-SourceSha` and fails if they differ.
5. Confirm `Directory.Build.props` names `<Version>0.3.0-preview.10</Version>` and `docs\releases\windows-0.3.0-preview.10.md` exists. If either is not true at the handed-off SHA, mark packaging BLOCKED; do not silently package or test a different identity.
6. Package that checkout with the equivalent of:

   ```powershell
   & .\scripts\release\pack-windows.ps1 `
     -Version 0.3.0-preview.10 `
     -SourceSha <sha> `
     -DotNetPath <pinned-dotnet-11.0.101.exe> `
     -VpkPath <matching-vpk.exe>
   ```

7. The documented Velopack CLI requires a matching .NET 10 runtime. Keep `DOTNET_ROOT` and `DOTNET_HOST_PATH` unset when invoking `vpk.exe`; pass the pinned .NET 11 executable with `-DotNetPath`.
8. Do not build or run in the maintainer's real profile. Use isolated settings and log paths.
9. Verify the Setup.exe SHA-256 against the maintainer's recorded value.
10. Record `NotSigned` as the expected Authenticode state unless the maintainer supplied a different approved artifact.

No tag, release, workflow run or public publication is allowed for this run.

### 3.3 Isolated profile setup

Run this setup in a non-elevated PowerShell session:

```powershell
$root = 'C:\MM-Validation-T'
$media = "$root\media"
$out = "$root\out"
$ev = "$root\evidence"
$settings = "$root\MediaMatch-profile\settings"
$logs = "$root\MediaMatch-profile\logs"

New-Item -ItemType Directory -Force -Path `
  $media,$out,$ev,"$root\candidate",$settings,$logs | Out-Null

[Environment]::SetEnvironmentVariable(
  'MEDIAMATCH_SETTINGS_DIR', $settings, 'User')
[Environment]::SetEnvironmentVariable(
  'MEDIAMATCH_LOG_DIR', $logs, 'User')
```

Open a new PowerShell session and verify:

```powershell
$env:MEDIAMATCH_SETTINGS_DIR
$env:MEDIAMATCH_LOG_DIR
Test-Path "$env:LOCALAPPDATA\MediaMatch"
Test-Path "$env:LOCALAPPDATA\MediaMatch.Desktop"
```

Both printed paths must be separate and contain `MediaMatch` once. Both default-profile tests must return `False` for an absent-profile preflight.

Create 500 synthetic empty batch files and the known small media fixtures. Use separate inventories before and after every mutating test:

```powershell
function Save-Inventory([string]$Dir,[string]$Name) {
  Get-ChildItem -LiteralPath $Dir -Recurse -File -ErrorAction SilentlyContinue |
    Get-FileHash -Algorithm SHA256 |
    Select-Object Hash,
      @{Name='Path';Expression={
        $_.Path.Substring($Dir.Length).TrimStart('\')
      }} |
    Sort-Object Path |
    Export-Csv -NoTypeInformation "$ev\$Name.csv"
}
```

Use inventories for Copy, Move, revert and uninstall checks. A passing UI result is not sufficient when the disk state can change.

After all tests and evidence collection, close the app and remove the User-scope overrides:

```powershell
[Environment]::SetEnvironmentVariable('MEDIAMATCH_SETTINGS_DIR', $null, 'User')
[Environment]::SetEnvironmentVariable('MEDIAMATCH_LOG_DIR', $null, 'User')
```

## 4. Test matrix

The PASS criterion is exact in this matrix. A test that cannot execute is BLOCKED or NOT RUN with a reason, never PASS.

| Finding or issue | PR | Test ID | What is retested | Pass criterion | Scout verdict |
|---|---|---|---|---|---|
| #179 F-01 | #182 | T17 | Isolated uninstall profile creation | Absent profile stays absent; seeded profile metadata remains unchanged; installer and shortcut disappear |  |
| #29 / #74 F-02 | #186 merged | T7 | Repeat Copy and no-op plans | Original two Copy sessions only; repeat creates no work; both originals revert 2 to 1 to 0 with sources unchanged |  |
| #29 / #74 F-02 | #186 merged | T2a-T2g | No-op guidance and accessibility | Informational guidance, no red no-op warning, visible label and reachable keyboard focus |  |
| #29 / #74 F-02 | #186 merged | T5a | Mixed valid/already-organized batch | Counts and labels agree; only real work is applied and journaled |  |
| #29 / #74 F-02 | #186 merged | T6 / T6b | Cancelled batch | Cancelled rows are not reported as already organized; processed and unprocessed work are distinguishable |  |
| #29 / #74 F-02 | #186 merged | T13b | Case-only Move Test Plan | Test Plan keeps a case-only Move applicable; completed Apply renames and cancelled Test Plan changes no files |  |
| #167 D-27 F-03 | #183 | T12 | 500-file load and clear | Visible text, prefixed UIA Name and Polite events agree; one UIA event and one Narrator phrase per operation |  |
| #47 F-07 | #187 | F-07 | Provider calls during Apply | Positive Breaking Bad S01E01 "Pilot"/TVmaze 169 baseline; Copy and Move each have zero Apply delta and matching result bytes |  |
| #180 F-08 | #184 | T5 | Bare and prefixed help | `help` and `help rename` exit 0; unknown target exits 2; no data or provider side effects |  |
| #181 F-09 | #185 | T9 | Automatic and manual Match cancellation focus | Focus returns to Match or the affected row, never `PART_BackButton` or `PART_PaneToggleButton` |  |
| #167 D-36 | #185 | T10 | Two successive History reverts | Focus is `HistoryRevertResultToggle`, not a title-bar navigation part |  |
| #35 / #61 | — | T0, T1, T2, T11 | Install, identity, first Home, visual smoke and persistence | Candidate identity, Home controls and settings persistence match this build |  |
| #68 | — | T6 | Ambiguous picker cancellation smoke | All choices cancel cleanly and leave data unchanged |  |
| #41 / #74 | — | T4 | Copy, Move, Test Plan and undo smoke | Exact destinations and hashes, source retention/removal and undo work |  |
| #131 / #44 | — | T12, T14 | Live-region and Narrator smoke | Human observation is recorded, no inference of speech |  |

## 5. Per-test procedures

Evidence names use `<test-id>-<theme>-<window-size>-<what>.png`.

### T0: install and identity

1. Preflight default profile absence and the isolated settings and log paths.
2. Copy the exact Setup.exe to `C:\MM-Validation-T\candidate`.
3. Verify its SHA-256 and Authenticode status.
4. With maintainer approval, run Setup.exe from a non-elevated PowerShell session.
5. Wait for auto-launch and capture installer and first-screen evidence.
6. Confirm the app opens to the expected candidate state and that only the isolated settings and log paths are used.
7. Record the ProductVersion and source SHA from the maintainer's identity block.

PASS only if the package identity and source SHA match Candidate T. An instruction or first-run branch mismatch is not a fix-wave pass/fail without a finding-specific criterion.

### T17: uninstall profile check from #182

Run the absent-profile case and a seeded-profile case on a fresh disposable image.

1. Before installation, confirm the default profile is absent.
2. Set `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` to separate disposable paths.
3. Install Candidate T, launch once, exit normally and verify the default profile stays absent.
4. Open Settings > Apps > Installed apps > Media Match > Uninstall.
5. Record existence and directory creation/last-write metadata immediately before uninstall, while removal is visible and after the installed directory disappears. Record the same three observation points for the seeded case.
6. Verify the installation and shortcut are removed.
7. Verify the isolated settings and undo history remain.
8. Reset the disposable image. Only for this T17 seeded case, pre-seed the disposable `%LOCALAPPDATA%\MediaMatch` with synthetic sentinel files.
9. Record only sentinel names, lengths, creation/last-write timestamps and the directory creation/last-write timestamps.
10. Repeat installation and removal. The seeded directory and all recorded sentinel and directory metadata must remain unchanged before, during and after uninstall.

PASS only for both absent and seeded cases. Never inspect or delete a real profile.

### T1: first-run Home smoke

On the empty state, verify labeled Add actions, disabled Match and Apply states, and visible Add > Match > Review > Apply guidance.

Required controls include `MatchPreviewButton` and `RenameApplyButton`. Mark BLOCKED if the controls are missing from the installed build. Record UIA names and enabled states.

### T2: theme, size and title smoke

Capture Home in Light, Dark and Aquatic or the available approved High Contrast theme at default, minimum 520x640 DIP and maximized when supported.

Verify:

1. `MatchPreviewButton` and `RenameApplyButton` expose their expected enabled states.
2. `WorkflowGuidanceBar` or `CompactWorkflowGuidance` remains visible and readable.
3. Review and drop surfaces are reachable.
4. Text, focus rings and title-bar controls remain legible.

This smoke does not replace the Candidate T focus and live-region procedures.

### T5: console help aliases from #184

Run every command in both the in-app console and a separately built terminal CLI from the same detached source SHA. The installed Velopack package contains `MediaMatch.App.exe`, not the CLI executable; do not try to invoke `MediaMatch.CLI` from the install root.

Use `MainNavigationConsole` to open the in-app console. In a new non-elevated shell with the same `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` values from section 3.3, run:

```powershell
$env:MEDIAMATCH_SETTINGS_DIR
$env:MEDIAMATCH_LOG_DIR
dotnet run --project src\MediaMatch.CLI -- help
$LASTEXITCODE
```

Repeat the `dotnet run --project src\MediaMatch.CLI -- <input>` form for each remaining row and record `$LASTEXITCODE` immediately. If the CLI cannot be built from the exact SHA in the disposable environment, mark only the terminal half BLOCKED; continue the in-app half and do not report the whole T5 criterion as PASS.

| Input | Expected output | Exit code |
|---|---|---:|
| `help` | Root command help equivalent to `--help` | 0 |
| `help rename` | Rename command help equivalent to `rename --help` | 0 |
| `help nosuch` | Useful usage error naming `nosuch` and listing valid commands | 2 |
| `--help` | Root command help unchanged | 0 |
| `rename --help` | Rename command help unchanged | 0 |

All five requests must leave media unchanged, create no provider calls or plan and add no undo entry. The literal path arguments `scan help` and `rename help` must retain path meaning.

Record exact output and exit code. Do not substitute a screenshot for the machine-readable exit code.

### T7: repeat Copy no-op and idempotency

Use one explicit output root. Copy a movie and episode in separate sessions using:

- Movie pattern: `Movies/{n} ({y})/{n} ({y}){extension}`
- Series pattern: `Series/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}`
- Movie provider identity: Wikidata `Q83495`
- Episode provider identity: TVmaze `169`

Add the copied outputs to Home and Match them again with Copy.

PASS requires:

1. Both rows say `Already organized` in the merged build.
2. Metrics show `0/0 selected for Apply`.
3. `RenameApplyButton` is disabled.
4. Status and notification say `Already organized. Nothing to apply.`.
5. No path, hash, size or write-time changes occur.
6. No new History session or records are created; History still contains only the two original Copy sessions, each with exactly one record.
7. Revert the two original Copy sessions. Output count must fall `2 -> 1 -> 0`; both original sources remain unchanged.

Run one mixed batch with one already-organized item and one real Copy. Only the real item may be applied, counted or journaled; the resulting History session contains exactly one record.

### T2a-T2g: no-op guidance and accessibility

For PR #186, verify:

- T2a: `WorkflowGuidanceBar` or `CompactWorkflowGuidance` is Informational with title `Already organized`, an actionable next step is shown and no instruction to resolve rows is present. `RenameApplyButton` HelpText matches that guidance, while Apply remains disabled in the no-op state.
- T2b: With Narrator Scan mode off, use Tab and arrow keys for the human/Narrator check. The row says `<file>, <type>, already organized` once without `warning:`; the Source cell says `already organized`, not `no match`; the disabled checkbox says `<file>, Already organized, unavailable for Apply`. Record whether the no-op outcome is spoken once or twice.
- T2c: In Aquatic and Desert, the `Already organized` label is visible, no red warning line represents the no-op, and the focus ring remains visible.
- T2d: At 520x640 effective pixels (DIP), record display scale, size the window at DIP times scale, and check compact guidance, row labels and metrics for clipping.
- T2e: Tab order is Match -> file list -> Apply behavior. Disabled Apply is skipped or announced, focus is never lost and Ctrl+Enter does nothing misleading.
- T2f: Repeat the no-op, mixed-batch and cancellation checks in both Light and Dark. The label and Source text must be readable, the Informational icon and colour correct, and the cancellation warning legible with visible focus rectangles.
- T2g: If a target becomes identical after Match and before Apply, the post-batch result must be `Already organized. Nothing to apply.` with Informational severity and no History record.

### T5a: mixed batch labels

In a mixed batch, status, notification and row labels must agree on valid and already-organized counts. Guidance must use the exact title `Step 3 of 4: Review` or `Step 4 of 4: Apply`, as appropriate, not `No valid matches`.

### T6: cancelled batch and Ambiguous picker smoke

For an ambiguous episode, invoke a live Match and cancel through Escape, mouse and UIA. All choices must have distinguishable names. The app must remain responsive and inventories unchanged.

For PR #186, start a multi-file Copy and cancel mid-batch:

1. Unprocessed rows must show `Not applied: cancelled before this file was processed.` and remain in their prior review state, not `Already organized`.
2. Narrator must not say already organized; it must not say a warning on an already-organized row.
3. Apply is disabled until re-Match. This is Kobayashi N6: cancelled rows remain checked while Apply waits for a fresh preview.
4. Guidance is `New preview required` or `Completed` and tells the user to Choose Match.
5. History contains only processed files.

T6b cancel accessibility: run the cancelled batch with Narrator, Light, Dark and High Contrast. A cancelled row Name must be `<file>, <type>, <status>, warning: Not applied: cancelled before this file was processed.` and never already organized. The Source cell is not already organized. Confirm the Apply HelpText explains the disabled state and live keyboard focus remains usable.

### T13b: Test Plan and case-only Move

Run both a case-only Move and a repeat Copy:

- For case-only Move `movie.mkv` -> `Movie.mkv`, Test Plan must retain the row as applicable, Apply must perform the rename and completed status must be announced once.
- For repeat Copy, Test Plan must report no applicable work and the no-op state must not create a History record.
- A cancelled Test Plan must say `Test Plan cancelled — <N> checked; no files changed.` and leave rows checked.
- `Apply` remains keyboard-reachable and available after both a completed Test Plan and a cancelled Test Plan; after the completed case, Ctrl+Enter performs the applicable action.

### T9: automatic and manual Match focus recovery from #185

Set up an ambiguous two-row disposable episode batch.

1. **T9 automatic recovery.** Add two disposable ambiguous episodes, select TVmaze and invoke Match through `MatchPreviewButton`.
2. When `MatchRecoveryDialog` opens automatically, press Escape on each dialog and wait for review to settle.
3. Record the focused UIA element. PASS if it is `MatchPreviewButton`, `ChooseMatchButton` or `MatchByProviderIdButton`, and never `PART_BackButton`.
4. Escape safety: no row is approved, Apply stays unavailable, no row is removed and source files remain unchanged.
5. **T9 manual path.** Invoke `ChooseMatchButton`, press Escape in `MatchRecoveryDialog`, and confirm focus returns to the invoker or affected row action, never `PART_BackButton`. Repeat the step 4 Escape safety checks: no row is approved, Apply stays unavailable, no row is removed and source files remain unchanged.
6. **Theme and size matrix.** Run automatic and manual recovery in Dark and Light, at default size and 520x640 effective pixels (DIP).
7. **Status and focus speech after Match.** Record whether Narrator speaks the final status `N valid; N need review` and the final focus target. Never substitute UIA text for speech.
8. **T9 Narrator.** After the last Escape, the final settled announcement must be `Match and preview files, button` or the row action. Record separately whether Back or Navigation is spoken transiently; transient speech is an observation, while the final settled target remains the PASS criterion.
9. **High Contrast.** In Aquatic and Desert, repeat automatic and manual recovery and check the focus ring.
10. **Ctrl+M.** Press Ctrl+M from a review row and from the source list. Focus stays where the shortcut was pressed.
11. **Moving away during Match.** Start Match, then Tab to the source list or a navigation item before it finishes. Focus is not pulled back.

Fresh launch with no back stack:

12. Launch Home as the first page and confirm the Back button is hidden.
13. Open automatic recovery and press Escape.
14. Confirm focus is not on `PART_PaneToggleButton`; the settled element is Match or the affected row action.

A 520x640 layout must keep the focused control scrolled into view. If Narrator or High Contrast is unavailable, mark the human check BLOCKED, not PASS.

### T10: successive History reverts from #185

Open History and run Revert twice on two separate sessions.

1. Invoke `UndoSelectedSessionButton` and wait for the first revert result.
2. Record the focused UIA element.
3. Confirm `HistoryRevertResultToggle` receives focus, never `PART_BackButton`.
4. Select the next session and invoke `UndoSelectedSessionButton` again.
5. Confirm the second revert also restores focus to `HistoryRevertResultToggle`.
6. Expand the result and verify the identical `Reverted 1 operation.` summary and per-entry results remain reachable.
7. Run this check in Dark and Light at default size and 520x640 effective pixels (DIP).
8. **T10 Narrator.** On both reverts, Narrator announces the summary and collapsed or expanded state; Enter or Space expands the result and exposes per-entry results.
9. **Tab sequence.** The Tab count from `UndoSelectedSessionButton` to `HistorySessionList` is the same before and after a revert.
10. **High Contrast.** Repeat T10 in both Aquatic and Desert and check the focus ring.
11. **520x640 layout.** The History Expander header is fully visible and unclipped, and a focused control is scrolled into view.
12. **Failed revert.** On the `Revert error:` path, record the final focus owner.

### T12: Home announcements from #183

Use a clean Home page in Light and start two independent app-scoped UIA listeners targeting `StatusMessageText` for event id `20024`.

Record for each listener:

- timestamp
- element Name
- `UIA_LiveSettingPropertyId`
- visible text
- load or clear phase

Expected `UIA_LiveSettingPropertyId` (`30135`) is **1 (Polite)**. The visible `Text` and UIA `Name` intentionally differ only by the panel prefix.

1. Add the 500-file synthetic folder through the Add folder path.
2. Confirm the visible load count is exactly `500`.
3. Every listener must record exactly one event during load with Name `Rename: 500 file(s) loaded`; the visible text is `500 file(s) loaded`.
4. Select all sources and remove the selection.
5. Confirm the visible clear text is `No files loaded. Add files to begin.`.
6. Every listener must record exactly one event during clear with Name `Rename: No files loaded. Add files to begin.`.
7. Repeat load and clear once without restarting the app. Cumulative per listener must be load 2 and clear 2.
8. Compare both listeners and require agreement on event ordering, timestamps, element `StatusMessageText`, visible text, UIA Name, LiveSetting and per-phase counts. Do not compare only the final cumulative count. If a second event appears, record each event's timestamp, Name and LiveSetting.

Narrator pass, on the maintainer's second Windows 11 PC:

1. Use the maintainer's second Windows 11 PC with Narrator at default verbosity.
2. Open the Rename tab and put focus on the file list.
3. Listen while loading and clearing the 500-file folder, including the repeated cycle. Record the verbatim spoken phrase and count for every phase; expect one `Rename: 500 file(s) loaded` on load and one `Rename: No files loaded. Add files to begin.` on clear, with no per-file burst.
4. Spot-check one Match terminal `Preview ready: ...` announcement, one Apply plus Undo cycle and one unsupported-file drop; each must announce once.
5. A silence, double phrase or per-file burst fails D-27. NVDA is optional; if tested, report NVDA separately from Narrator.

UIA pass and Narrator pass are separate. A passing UIA count does not pass speech.

### F-07: positive-control-to-zero-delta provider count from #187

Use a local counting provider or capture the provider HTTP request log.

1. Run Match for Breaking Bad S01E01.
2. Require at least one counted search or fetch event. A zero baseline means BLOCKED, not PASS, because the counter's positive control did not run.
3. Record the expected identity: series `Breaking Bad`, season `1`, episode `1`, title `Pilot`, provider identity TVmaze `169`.
4. Apply the reviewed Copy plan. Capture the provider count immediately before Apply and after Apply.
5. Require zero new search/fetch events and no new provider HTTP request in the Copy Apply window.
6. Verify the destination bytes and SHA-256 exactly equal the original; separately verify the source bytes and SHA-256 remain unchanged.
7. Repeat from fresh disposable files for a reviewed Move plan.
8. Require zero new search/fetch events and no new provider HTTP request in the Move Apply window.
9. Verify the destination bytes and SHA-256 exactly equal the original and the source is absent.

PASS additionally requires:

- exact reviewed destination for Copy and Move
- destination bytes and SHA-256 equal to the original for both Copy and Move
- source bytes and SHA-256 unchanged after Copy, as a separate check
- source absent after Move
- one undo record with reviewed session, path and action identity

Do not infer provider behavior from missing telemetry. No count data means BLOCKED.

### T11: settings persistence and corrupt-file smoke

Change the theme and Save, restart and reopen Settings. Verify persistence.

For the locked-file check, close the app first, copy the isolated `settings.json` to the evidence folder, then hold the evidence-verified profile file open exclusively. Launch the app while the lock is held, open Settings, change a setting and attempt Save; only after recording the retry or failure behavior, close the app and dispose the lock handle. This sequence ensures the lock exists before Save. Restore the file, then replace it with `{ not json`, launch once and confirm the app remains responsive.

Restore from the evidence copy before the next test.

### T4: Copy, Move, Test Plan and undo smoke

Add the 3 Breaking Bad fixtures, Match through TVmaze and review exact destinations.

1. Run Test Plan and inventory; it must change no files.
2. Apply Copy.
3. Verify destination hashes match sources and sources remain present.
4. Run Undo and compare the inventory.
5. Repeat with Move.
6. Verify Move removes sources and Undo restores paths and hashes.

Use no real provider key other than the approved TVmaze keyless path. Mark provider-call measurement BLOCKED unless F-07 evidence is available.

### T17 and T11 evidence

Store only the redacted UI and inventory evidence. Never publish raw `settings.json` if it contains personal paths or non-public identifiers.

## 6. Items intentionally not fixed or not yet retested

The following are known, but are not Candidate T fix targets:

| Item | Why Scout must not report it fixed | Scout action |
|---|---|---|
| F-04 first-run onboarding | The Candidate S instruction compared onboarding to Home; onboarding and Home are separate states | Test onboarding and Home separately only if the maintainer explicitly asks |
| F-05 diagnostics version format | Candidate S showed full ProductVersion in diagnostics; this is a contract question, not a fix-wave defect | Record the exact build contract; do not report F-05 as a regression |
| F-06 console timing | Candidate S measurements included driver and sampling overhead and did not establish app slowdown | NOT RUN unless a separate release gate asks for isolated timing |
| F-10 OMDb visibility | It was an observation and remains a separate maintainer/credential decision | Do not retest or report as a Candidate T fix |
| T3 console toggle | Candidate S could not isolate app latency from driver and sampling overhead | NOT RUN unless the maintainer explicitly requests the original T3 timing exercise; then use the coordinator runbook wording and record that no Candidate T regression verdict is implied |
| T13 Explorer drag-and-drop | Harness cannot prove real Explorer drag; no fix is present | BLOCKED unless the maintainer drags by hand |
| T14 Narrator and UIA | No speech or independent audio evidence can be inferred | BLOCKED if there is no audio; verify the UIA portions separately |
| T15 real OMDb | No real credential or live OMDb lookup is available | BLOCKED for credential-dependent work |
| Hostile titles and multi-disc metadata | Candidate S lacked a working metadata route | BLOCKED unless a disposable NFO or metadata fixture is approved |
| macOS/Linux native GUI | Candidate T native scope is Windows 11 for this run | NOT RUN |
| PR #186 same-file spelling residual | The merged fix does not resolve 8.3 short names, junctions or symlinked directories, drive-letter versus UNC spellings or all `\\?\` forms | NOT A Candidate T regression: Copy remains no-clobber fail-safe; only a legacy undo record naming one file through two such spellings retains residual risk |
| Kobayashi N6 cancelled selection | Cancelled rows remain checked while Apply is disabled until a fresh Match/preview | Record this as an accepted UX limitation; T6 must verify guidance and Apply state, not count it as already organized |

F-09 automatic Match focus and D-36 History revert are covered by #185. A transient title-bar focus before the final settle is not a pass if the final settled focus is wrong.

## 7. Evidence and reporting format

Reuse the Candidate S evidence layout:

```text
docs/validation/<candidate-t-report-directory>/
  README.md
  observations.json
  evidence-redacted.zip
  manifest.sha256.txt
```

### README identity block

```text
Candidate: T
Source SHA: <40 hex>
Setup SHA-256: <64 hex>
Authenticode: <NotSigned expected>
ProductVersion: <after install>
Windows: <winver build>
Display: <resolution and scale>
Start UTC: <timestamp>
```

### observations.json layout

Reuse Candidate S step IDs. At minimum, publish:

```json
{
  "candidate": "T",
  "source": "<40 hex>",
  "productVersion": "<installed product version>",
  "installer": {
    "sha256": "<64 hex>",
    "bytes": 0,
    "authenticode": "NotSigned"
  },
  "steps": {
    "T0": {
      "result": "PASS",
      "source": "<40 hex>",
      "notes": "<observation>"
    }
  }
}
```

Use only PASS, FAIL, BLOCKED or NOT RUN. Every result requires a reason. BLOCKED and NOT RUN are not treated as PASS.

Do not publish:

- real API keys
- real profile paths or file contents
- credentials
- raw logs containing personal identifiers
- private journal identifiers
- application binaries
- any private evidence archive

Generate and publish a SHA-256 manifest covering only the public README, observations JSON and redacted ZIP. Verify every public file against the manifest before reporting it.

Evidence for a UI verdict must include:

- screenshot or UIA output
- theme
- window size
- display scale
- exact control AutomationId or Name
- visible text
- PASS/FAIL reason

Narrator evidence must include an audio screen recording or verbatim maintainer/Narrator transcript. Never infer speech from UIA text.

## 8. Result template

Copy this table into the evidence README:

| Test | Verdict | Evidence | Notes |
|---|---|---|---|
| T0 | NOT RUN |  |  |
| T1 | NOT RUN |  |  |
| T2 | NOT RUN |  |  |
| T2a | NOT RUN |  |  |
| T2b | NOT RUN |  |  |
| T2c | NOT RUN |  |  |
| T2d | NOT RUN |  |  |
| T2e | NOT RUN |  |  |
| T2f | NOT RUN |  |  |
| T2g | NOT RUN |  |  |
| T3 | NOT RUN |  | Maintainer-optional |
| T4 | NOT RUN |  |  |
| T5 | NOT RUN |  |  |
| T5a | NOT RUN |  |  |
| T6 | NOT RUN |  |  |
| T6b | NOT RUN |  |  |
| T7 | NOT RUN |  |  |
| T9 | NOT RUN |  |  |
| T10 | NOT RUN |  |  |
| T11 | NOT RUN |  |  |
| T12 | NOT RUN |  |  |
| T13 | NOT RUN |  | Use BLOCKED if a real Explorer drag is attempted but unavailable |
| T13b | NOT RUN |  |  |
| T14 | NOT RUN |  | Use BLOCKED if speech/audio evidence is unavailable |
| T15 | NOT RUN |  | Use BLOCKED when the maintainer does not provide a real credential |
| T17 | NOT RUN |  |  |
| F-07 | NOT RUN |  |  |

Do not add subcheck PASS counts as additional test PASS counts. Report step-level verdicts first, then finding status.

The Candidate S all-step baseline was 12 PASS, 6 FAIL and 5 BLOCKED. Candidate T verdicts must reflect only the exact candidate package and source SHA recorded above.

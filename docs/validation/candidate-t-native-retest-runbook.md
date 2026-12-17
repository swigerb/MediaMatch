# Candidate T native retest runbook

This is the executable native retest runbook for Microsoft Scout. It validates Candidate T on a separate Windows 11 PC while the maintainer watches. It follows the Candidate S terminology and finding layout:

- Candidate S report: `docs/validation/2026-12-17-candidate-s/README.md`
- Machine-readable observations: `docs/validation/2026-12-17-candidate-s/observations.json`
- Candidate S source: `1d674fc83ee331791ecc4bfc86f12456489bf206`
- Candidate S native results: 12 PASS, 6 FAIL, 5 BLOCKED

This document is not independent designer sign-off, release approval or issue closure.

## 1. Purpose and scope

Candidate T is the live `swigerb-integration-1-0` integration tip after the merged fix wave, with the package product identity `0.3.0-preview.10`.

Do not copy a source SHA into this runbook. Before testing, the maintainer records the exact 40-character source SHA and the package SHA-256 in the evidence `README.md` identity block. Candidate T remains unverified until that exact source and package are retested. The source SHA and package identity are published only in Scout's evidence report.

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
2. Never inspect, modify or delete a real `%LOCALAPPDATA%\MediaMatch` or `%LOCALAPPDATA%\MediaMatch.Desktop` profile.
3. Before installation, preflight both default paths and stop if either exists. Do not back up, merge or overwrite an existing real profile.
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

1. Obtain the exact source SHA from the maintainer.
2. Do not fetch or add tags, releases or publication state.
3. Read `scripts/release/README.md` and use `scripts/release/pack-windows.ps1`.
4. Pass the exact source SHA and a .NET 11.0.101 SDK environment.
5. The documented Velopack CLI requires a matching .NET 10 runtime. Keep `DOTNET_ROOT` and `DOTNET_HOST_PATH` unset when invoking `vpk.exe`; pass the pinned .NET 11 executable with `-DotNetPath` when required by the script.
6. Do not build or run in the maintainer's real profile. Use isolated settings and log paths.
7. Verify the Setup.exe SHA-256 against the maintainer's recorded value.
8. Record `NotSigned` as the expected Authenticode state unless the maintainer supplied a different approved artifact.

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

## 4. Test matrix

The PASS criterion is exact in this matrix. A test that cannot execute is BLOCKED or NOT RUN with a reason, never PASS.

| Finding or issue | PR | Test ID | What is retested | Pass criterion | Scout verdict |
|---|---|---|---|---|---|
| #179 F-01 | #182 | T17 | Isolated uninstall profile creation | Absent profile stays absent; seeded profile metadata remains unchanged; installer and shortcut disappear |  |
| #29 / #74 F-02 | #186 merged | T7 | Repeat Copy and no-op plans | No work, no History session and no data change |  |
| #29 / #74 F-02 | #186 merged | T2a-T2g | No-op guidance and accessibility | Informational guidance, no red no-op warning, visible label and reachable keyboard focus |  |
| #29 / #74 F-02 | #186 merged | T5a | Mixed valid/already-organized batch | Counts and labels agree; only real work is applied and journaled |  |
| #29 / #74 F-02 | #186 merged | T6 / T6b | Cancelled batch | Cancelled rows are not reported as already organized; processed and unprocessed work are distinguishable |  |
| #29 / #74 F-02 | #186 merged | T13b | Case-only Move Test Plan | Test Plan keeps a case-only Move applicable; completed Apply renames and cancelled Test Plan changes no files |  |
| #167 D-27 F-03 | #183 | T12 | 500-file load and clear | Exactly one UIA live-region event per load and clear and exactly one Narrator phrase per operation |  |
| #47 F-07 | #187 | F-07 | Provider calls during Apply | Positive Match count; Copy Apply and Move Apply each have a zero delta |  |
| #180 F-08 | #184 | T5 | Bare and prefixed help | `help` and `help rename` exit 0; unknown target exits 2; no data or provider side effects |  |
| #181 F-09 | #185 | T9 | Automatic and manual Match cancellation focus | Focus returns to Match or the affected row, never `PART_BackButton` or `PART_PaneToggleButton` |  |
| #167 D-36 | #185 | T10 | Two successive History reverts | Focus is `HistoryRevertResultToggle`, not a title-bar navigation part |  |
| #35 / #61 | — | T0, T1, T2, T11 | Install, identity, first Home, visual smoke and persistence | Candidate identity, Home controls and settings persistence match this build |  |
| #68 | — | T6 | Ambiguous picker cancellation smoke | All choices cancel cleanly and leave data unchanged |  |
| #41 / #74 | — | T4 | Copy, Move, Test Plan and undo smoke | Exact destinations and hashes, source retention/removal and undo work |  |
| #131 / #44 | — | T14, T17 | Live-region and Narrator smoke | Human observation is recorded, no inference of speech |  |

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
5. Record default-profile existence immediately before uninstall, while removal is visible and after the installed directory disappears.
6. Verify the installation and shortcut are removed.
7. Verify the isolated settings and undo history remain.
8. Reset the disposable image and pre-seed a synthetic default profile.
9. Record only sentinel names, lengths and creation/write timestamps.
10. Repeat installation and removal. The seeded directory and sentinel metadata must remain unchanged.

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

Run every command in both the in-app console and the terminal CLI. Use `MainNavigationConsole` to open the console.

| Input | Expected output | Exit code |
|---|---|---:|
| `help` | Root command help equivalent to `--help` | 0 |
| `help rename` | Rename command help equivalent to `rename --help` | 0 |
| `help nosuch` | Useful usage error naming `nosuch` and listing valid commands | 2 |
| `--help` | Root command help unchanged | 0 |
| `rename --help` | Rename command help unchanged | 0 |

All five requests must leave media unchanged, create no provider calls or plan and add no undo entry. The literal path argument `scan help` must retain path meaning.

Record exact output and exit code. Do not substitute a screenshot for the machine-readable exit code.

### T7: repeat Copy no-op and idempotency

Use one explicit output root. Copy a movie and episode in separate sessions using:

- Movie pattern: `Movies/{n} ({y})/{n} ({y}){extension}`
- Series pattern: `Series/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}`

Add the copied outputs to Home and Match them again with Copy.

PASS requires:

1. Both rows say `Already organized` in the merged build.
2. Metrics show `0/0 selected for Apply`.
3. `RenameApplyButton` is disabled.
4. Status and notification say `Already organized. Nothing to apply.`.
5. No path, hash, size or write-time changes occur.
6. No new History session or records are created.

Run one mixed batch with one already-organized item and one real Copy. Only the real item may be applied, counted or journaled.

### T2a-T2g: no-op guidance and accessibility

For PR #186, verify:

- T2a: `WorkflowGuidanceBar` or `CompactWorkflowGuidance` is Informational and title `Already organized`; there is an actionable Apply state and no instruction to resolve rows.
- T2b: Human/Narrator check: the row says `<file>, <type>, already organized` once without `warning:`; the Source cell says `Already organized`, not `no match`; the disabled checkbox says `<file>, Already organized, unavailable for Apply`; record whether the no-op outcome is spoken once or twice.
- T2c: In Aquatic and Desert, no red warning line represents the no-op; the focus ring remains visible.
- T2d: At 520x640 effective pixels (DIP), record display scale, size the window at DIP times scale, and check compact guidance, row labels and metrics for clipping.
- T2e: Keyboard order is usable, disabled Apply is skipped or announced and Ctrl+Enter does nothing misleading.
- T2f: Repeat the no-op, mixed-batch and cancellation checks in both Light and Dark. The label and Source text must be readable, the Informational icon and colour correct, and the cancellation warning legible with visible focus rectangles.
- T2g: If a target becomes identical after Match and before Apply, the post-batch result must be `Already organized. Nothing to apply.` with Informational severity and no History record.

### T5a: mixed batch labels

In a mixed batch, status, notification and row labels must agree on valid and already-organized counts. Guidance must be Step 3/4, not `No valid matches`.

### T6: cancelled batch and Ambiguous picker smoke

For an ambiguous episode, invoke a live Match and cancel through Escape, mouse and UIA. All choices must have distinguishable names. The app must remain responsive and inventories unchanged.

For PR #186, start a multi-file Copy and cancel mid-batch:

1. Unprocessed rows must show `Not applied: cancelled before this file was processed.` and remain in their prior review state, not `Already organized`.
2. Narrator must not say already organized; it must not say a warning on an already-organized row.
3. Apply is disabled until re-Match. This is Kobayashi N6: cancelled rows remain checked while Apply waits for a fresh preview.
4. Guidance is `New preview required` or `Completed` and tells the user to Choose Match.
5. History contains only processed files.

T6b cancel accessibility: run the cancelled batch with Narrator, Light, Dark and High Contrast. A cancelled row must say `<file>, warning: Not applied: cancelled before this file was processed.` and never already organized. The Source cell is not already organized. Confirm the Apply HelpText explains the disabled state and live keyboard focus remains usable.

### T13b: Test Plan and case-only Move

Run both a case-only Move and a repeat Copy:

- For case-only Move `movie.mkv` -> `Movie.mkv`, Test Plan must retain the row as applicable, Apply must perform the rename and completed status must be announced once.
- For repeat Copy, Test Plan must report no applicable work and the no-op state must not create a History record.
- A cancelled Test Plan must say `Test Plan cancelled — <N> checked; no files changed.` and leave rows checked.
- `Apply` remains keyboard-reachable after a completed Test Plan and Ctrl+Enter performs the applicable action.

### T9: automatic and manual Match focus recovery from #185

Set up an ambiguous two-row disposable episode batch.

1. **T9 automatic recovery.** Add two disposable ambiguous episodes, select TVmaze and invoke Match through `MatchPreviewButton`.
2. When `MatchRecoveryDialog` opens automatically, press Escape on each dialog and wait for review to settle.
3. Record the focused UIA element. PASS if it is `MatchPreviewButton`, `ChooseMatchButton` or `MatchByProviderIdButton`, and never `PART_BackButton`.
4. Escape safety: no row is approved, Apply stays unavailable, no row is removed and source files remain unchanged.
5. **T9 manual path.** Invoke `ChooseMatchButton`, press Escape in `MatchRecoveryDialog`, and confirm focus returns to the invoker or affected row action, never `PART_BackButton`.
6. **Theme and size matrix.** Run automatic and manual recovery in Dark and Light, at default size and 520x640 effective pixels (DIP).
7. **Status and focus speech after Match.** Record whether Narrator speaks the final status and final focus target. Never substitute UIA text for speech.
8. **T9 Narrator.** After the last Escape, the final settled announcement must name the Match or row action, not Back or Navigation.
9. **High Contrast.** In Aquatic and Desert, repeat automatic and manual recovery and check the focus ring.
10. **Ctrl+M.** Press Ctrl+M from a review row and from the source list. Focus stays where the shortcut was pressed.
11. **Moving away during Match.** Start Match, then Tab to the source list or a navigation item before it finishes. Focus is not pulled back.

Fresh launch with no back stack:

12. Launch Home as the first page.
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
10. **520x640 layout.** The History Expander header is fully visible and unclipped, and a focused control is scrolled into view.
11. **Failed revert.** On the `Revert error:` path, record the final focus owner.

### T12: Home announcements from #183

Use a clean Home page in Light and start two independent app-scoped UIA listeners targeting `StatusMessageText` for event id `20024`.

Record for each listener:

- timestamp
- element Name
- `UIA_LiveSettingPropertyId`
- visible text
- load or clear phase

Expected LiveSetting is 1 for Polite.

1. Add the 500-file synthetic folder.
2. Confirm the visible load count is exactly `500`.
3. Every listener must record exactly one event during load with Name `Rename: 500 file(s) loaded`.
4. Select all sources and remove the selection.
5. Confirm the visible clear text is `Rename: No files loaded. Add files to begin.`.
6. Every listener must record exactly one event during clear with that Name.
7. Repeat load and clear once. Cumulative per listener must be load 2 and clear 2.
8. Run both listeners and require agreement on timestamps, text and LiveSetting.

Narrator pass, on the maintainer's second Windows 11 PC:

1. Turn Narrator on.
2. Listen while loading and clearing the 500-file folder.
3. Record the verbatim spoken phrase and count.
4. A double load phrase or missing clear phrase fails T12.

UIA pass and Narrator pass are separate. A passing UIA count does not pass speech.

### F-07: positive-control-to-zero-delta provider count from #187

Use a local counting provider or capture the provider HTTP request log.

1. Run Match for a known TVmaze episode.
2. Record the Match provider search/fetch count.
3. Record the expected episode identity, season, episode and title.
4. Apply the reviewed Copy plan.
5. The provider count delta between before and after Apply must be zero.
6. Repeat with a fresh disposable file for a reviewed Move plan.
7. The Move Apply count delta must also be zero.

PASS additionally requires:

- exact reviewed destination
- source bytes and SHA-256 unchanged after Copy
- source absent after Move
- one undo record with reviewed session, path and action identity

Do not infer provider behavior from missing telemetry. No count data means BLOCKED.

### T11: settings persistence and corrupt-file smoke

Change the theme and Save, restart and reopen Settings. Verify persistence. With the app closed, copy `settings.json` to the evidence folder, lock it exclusively, attempt Save and record retry or failure behavior. Restore the file and replace it with `{ not json`, launch once and confirm the app remains responsive.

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
| T5 | NOT RUN |  |  |
| T6 | NOT RUN |  |  |
| T7 | NOT RUN |  |  |
| T9 | NOT RUN |  |  |
| T10 | NOT RUN |  |  |
| T12 | NOT RUN |  |  |
| T17 | NOT RUN |  |  |
| F-07 | NOT RUN |  |  |

Do not add subcheck PASS counts as additional test PASS counts. Report step-level verdicts first, then finding status.

The Candidate S all-step baseline was 12 PASS, 6 FAIL and 5 BLOCKED. Candidate T verdicts must reflect only the exact candidate package and source SHA recorded above.

# Candidate U native retest runbook

For the re-cut 1.0.0 Candidate V two-PC native retest, apply this runbook with
[Candidate V native retest delta](candidate-v-native-retest-delta.md). The U and
V evidence are separate exact builds; do not carry either verdict forward.

This is the executable native retest runbook for Microsoft Scout. It validates Candidate U on a separate Windows 11 PC while the maintainer watches. It follows the Candidate S and Candidate T terminology and finding layout:

- Candidate S report on branch `origin/docs/native-validation-s-20261217-public`: `docs/validation/2026-12-17-candidate-s/README.md`
- Machine-readable observations on that branch: `docs/validation/2026-12-17-candidate-s/observations.json`
- Candidate S source: `1d674fc83ee331791ecc4bfc86f12456489bf206`
- Candidate S native results: 12 PASS, 6 FAIL, 5 BLOCKED
- Candidate T source: `e166e7fb4c88bc61198df651bff968f96964a323`
- Candidate T package identity: `0.3.0-preview.10`

This document is not independent designer sign-off, release approval or issue closure.

## 1. Purpose and scope

Candidate U is the integration-tip SHA selected by the coordinator as the final 1.0.0 candidate, with package identity `1.0.0`, product version form `1.0.0+<40-hex-source-sha>`, Velopack channel `win-x64`, package ID `MediaMatch.Desktop`, and Setup name `MediaMatch.Desktop-win-x64-Setup.exe`.

Do not copy a source SHA or package hash into this runbook. Before testing, the coordinator's handoff publishes the exact 40-character candidate source SHA, exact tree hash, Setup SHA-256 and full NUPKG SHA-256. Scout records those values and `git rev-parse HEAD` / `git rev-parse HEAD^{tree}` in the evidence `README.md` identity block. Candidate U remains unverified until that exact source, tree, package and hashes are retested.

The fix-wave findings and issue mapping are:

| Finding | Issue | Fix PR | Retest |
|---|---|---|---|
| F-01 | #179 | #182 | T17 |
| F-02 | #29 / #74 | #186 merged | T7, T2, T5a, T6 |
| F-03 | #167 D-27 | #183 | T12 |
| F-07 | #47 | #187 | F-07 provider counter |
| F-08 | #180 | #184 | T5 |
| F-09 | #181 / #167 D-36 | #185 | T9, T10 |
| #138 / D-Q8 | Native 1.0 acceptance | — | U-D, U-B, U-F, U-HC, T16, T0, U-UP, U-FR, U-68, U-39, U-NAR, U-OMDB, Evidence gate, IDENTITY-POST |

F-04, F-05, F-06 and F-10 remain open (unresolved) or explicitly out of the fix wave; this runbook does not resolve them. Scout must follow the exclusion and BLOCKED sections below.

## 2. Ground rules

1. Use a disposable Windows 11 image or approved guest. Never open a real media library, real profile or real account.
Never use Windows Sandbox. Never run the candidate on a host profile or launch an unsigned candidate on the host.
2. `%LOCALAPPDATA%\MediaMatch` is the default application profile; `%LOCALAPPDATA%\MediaMatch.Desktop` is the Velopack install root. Before installation, allow only existence and metadata checks of both paths. Never read, inspect the contents of, modify or delete either path when it belongs to a real user.
3. Before installation, preflight both default paths and stop if either exists. The exceptions are the T17 seeded case, where only in that disposable image may Scout create `%LOCALAPPDATA%\MediaMatch` with synthetic sentinel files, and U-UP step 7, where the preview.9 root created in step 3 is expected. Do not back up, merge or overwrite any other existing profile.
4. Use separate disposable directories for settings and logs. Each path must contain `MediaMatch` exactly once.
5. Set both environment variables in a non-elevated PowerShell session. Open a new shell after setting them and verify the values before Setup.exe.
6. Do not enter real API keys. A synthetic marker may be used only for redaction testing. The maintainer enters and owns any real-key test.
7. Do not change Defender, Smart App Control or SmartScreen. Do not install a certificate or bypass the warning. An unsigned candidate may show SmartScreen; mark BLOCKED and stop if policy prevents approval.
8. Evidence is local until redacted. Remove personal identifiers, user paths, raw logs, credentials, private journals and application binaries from public output.
9. A hang limit is 30 seconds for an action and 90 seconds before termination. At 90 seconds, capture UIA or a screenshot, record the exact process PID and working set, terminate only that PID, and stop unless the maintainer explicitly permits one retry.
10. For any failure or crash, capture the first visible error, process state, UIA state and redacted log lines. Do not retry until the maintainer says "go."
11. Scout drives the app. The maintainer controls verdicts and secrets. No agent merges, closes, labels, tags or publishes.

## 3. Build and install the exact source

### 3.1 Candidate identity

Before installing, create this identity block in the report:

```text
Candidate: U
Source SHA: <maintainer-recorded 40 hex>
Tree Hash: <maintainer-recorded 40 hex>
Setup SHA-256: <64 hex>
Full NUPKG SHA-256: <64 hex>
Authenticode: <NotSigned expected>
ProductVersion: <after install>
Windows: <winver build>
Display: <resolution and scale>
Start UTC: <timestamp>
```

The source SHA must match the final integration-tip commit published by the coordinator. The tree hash must equal `git rev-parse HEAD^{tree}`. The package must be built from exactly that SHA.

### 3.2 Build and package

Reuse the existing Candidate S/T build and installation pattern:

1. Obtain the coordinator-published exact source SHA.
2. Do not fetch or add tags, releases or publication state.
3. Read `scripts/release/README.md` and `scripts/release/pack-windows.ps1`.
4. Run `git checkout --detach <sha>` before packaging. The script compares `HEAD` with `-SourceSha` and fails if they differ.
5. Confirm `Directory.Build.props` names `<Version>1.0.0</Version>` and `docs\releases\windows-1.0.0.md` exists. If either is not true at the handed-off SHA, mark packaging BLOCKED; do not silently package or test a different identity.
6. Package that checkout with the equivalent of:

   ```powershell
   & .\scripts\release\pack-windows.ps1 `
     -Version 1.0.0 `
     -SourceSha '<sha>' `
     -DotNetPath '<pinned-dotnet-11.0.101.exe>' `
     -VpkPath '<matching-vpk.exe>'
   ```

7. The documented Velopack CLI requires a matching .NET 10 runtime. Keep `DOTNET_ROOT` and `DOTNET_HOST_PATH` unset when invoking `vpk.exe`; pass the pinned .NET 11 executable with `-DotNetPath`.
8. Do not build or run in the maintainer's real profile. Use isolated settings and log paths.
9. Record the exact package names produced by the script. For a label-less `1.0.0` build, require Setup name `MediaMatch.Desktop-win-x64-Setup.exe`, Velopack channel `win-x64`, and package ID `MediaMatch.Desktop`. Do not infer the name from a preview build.
10. Verify Setup SHA-256 and the full `*-full.nupkg` SHA-256 against the coordinator's handoff values.
11. Record `git rev-parse HEAD` and `git rev-parse HEAD^{tree}` verbatim.
12. Record `git diff --stat e166e7fb4c88bc61198df651bff968f96964a323 <candidate> -- src` verbatim in the evidence; run it before and after packaging so the product-code delta since Candidate T is visible.
13. Verify the installed About/footer/diagnostics product version equals `1.0.0+<candidate SHA>` or the build's documented informational contract. If the package reports a different value, mark T0 FAIL; do not rewrite the package identity.
14. Record `NotSigned` as the expected Authenticode state unless the maintainer supplied a different approved artifact.

No tag, release, workflow run or public publication is allowed for this run.

### 3.3 Isolated profile setup

Run this setup in a non-elevated PowerShell session:

```powershell
$root = 'C:\MM-Validation-U'
$media = "$root\media"
$out = "$root\out"
$ev = "$root\evidence"
$settings = "$root\MediaMatch-profile\settings"
$logs = "$root\MediaMatch-profile\logs"

New-Item -ItemType Directory -Force -Path `
  $media,$out,$ev,"$root\candidate","$root\preview9",$settings,$logs | Out-Null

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

Create exactly 500 synthetic, supported-extension batch files and the known small media fixtures:

```powershell
New-Item -ItemType Directory -Force 'C:\MM-Validation-U\media\500-files' | Out-Null
1..500 | ForEach-Object {
  Set-Content -LiteralPath (
    'C:\MM-Validation-U\media\500-files\Show.S01E{0:000}.mkv' -f $_
  ) -Value 'x'
}
(Get-ChildItem -LiteralPath 'C:\MM-Validation-U\media\500-files' -File).Count
```

Require the final command to print `500` before running U-NAR.

Use separate inventories before and after every mutating test:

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

### 3.4 Post-landing identity binding

Record the exact Candidate U source SHA and its full tree hash as `U` and `U^{tree}` before landing. After the coordinator lands the candidate, fetch the actual `origin/master` and record the full source and tree values:

```powershell
git fetch origin --prune
$u = '<candidate-U-SHA>'
$uTree = git rev-parse "$u^{tree}"
$m = git rev-parse origin/master
$mTree = git rev-parse "$m^{tree}"
$u
$uTree
$m
$mTree
git diff --exit-code $u $m
```

The landing must be a fast-forward only: immediately before a maintainer-authorized `git push origin <U>:master`, require `git merge-base --is-ancestor origin/master <U>` to succeed. GitHub's merge button cannot fast-forward.

**Post-push `origin/master` verification.** Before the push, `origin/master` is expected to differ from `U`; that difference is not a STOP. After the maintainer-authorized fast-forward push, rerun the preceding `origin/master` comparison block. If `origin/master` still differs from `U`, STOP and report. If it equals `U`, record its exact source and tree equality and apply the release-workflow artifact rule:

Record the release-workflow Setup and full NUPKG SHA-256, bytes and installed ProductVersion. If they equal the natively tested installer, bind them. Otherwise rerun T0, U-UP, U-D, T4/F-07, T17-absent and T17-seeded against that installer. Until those reruns exist, IDENTITY-POST is BLOCKED; never substitute the locally built installer's results.

IDENTITY-POST is PASS only when the exact source and tree are bound to the release-workflow installer and either that installer matches the natively tested installer or all listed identity-sensitive reruns exist for it. A tree mismatch or an installer mismatch with a completed FAIL result is FAIL.

## 4. Test matrix

The PASS criterion is exact in this matrix. A test that cannot execute is BLOCKED or NOT RUN with a reason, never PASS.

| Finding or issue | PR | Test ID | What is retested | Pass criterion | Scout verdict |
|---|---|---|---|---|---|
| #179 F-01 | #182 | T17-absent | Isolated uninstall with an absent profile | Absent profile stays absent; installer and shortcut disappear; isolated settings and undo history remain |  |
| #179 F-01 | #182 | T17-seeded | Isolated uninstall with a synthetic seeded profile | Synthetic sentinel and directory metadata remain unchanged; installer and shortcut disappear; isolated settings and undo history remain |  |
| #29 / #74 F-02 | #186 merged | T7 | Repeat Copy and no-op plans | Original two Copy sessions only; repeat creates no work; both originals revert 2 to 1 to 0 with sources unchanged |  |
| #29 | — | T7b | Hostile-title, invalid-template, multi-disc and mixed-root preview safety | Deterministic `..` and `CON` sanitization names each warning; unknown/missing tokens and invalid templates fail closed; multi-disc music remains preview-only with actionable `Warnings[0]`, distinct configured roots are refused with the text recorded, and inventory is unchanged |  |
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
| #138 / D-Q5 | — | U-UP | Upgrade over preview.9 | Observe whether Velopack replaces rather than duplicates preview.9, leaves one 1.0.0 Apps entry, preserves the isolated setting and removes cleanly without changing F-01 absent-profile behavior |  |
| #138 D | — | U-D | Live log routing and writer attribution | Before/during/after evidence attributes every observed write; the app log is isolated and no unintended default-profile write occurs |  |
| #35 | — | U-FR | First-run onboarding and Home separately | Onboarding and the clean-Home state each expose the required accessible first-run route and disabled-state guidance |  |
| #68 | — | U-68 | Ambiguous-picker UIA cancel repetition | Every UIA attempt in at least 10 consecutive attempts produces repeatable cancellation, no stall or host freeze, no file changes and distinct choices |  |
| #142 / #61 | — | U-B | Console chord, focus, modal and repeat behavior | One Ctrl+Shift+C toggle per non-repeat press; focus returns correctly; modal open suppresses toggle; 520×640 remains usable |  |
| #39 / D-Q8 | — | U-39 | Real Explorer folder drop | Explorer delivers a real folder onto the real app and supported media load through the Home discovery path |  |
| #167 D-27 / #44 | — | U-NAR | Narrator Home speech | Narrator audibly speaks one operation-level load and clear phrase per action, with no per-file burst or duplicate phrase |  |
| #44 / #46 / #138 | — | T16 | Long console stream, retention and Copy/Clear | At least 10,000 events stream with bounded 1,000-entry retention, scroll-away/follow works, the final result is recorded and Copy/Clear operate on the retained output |  |
| #138 / #41 | — | U-OMDB | Real maintainer OMDb lookup | With a real maintainer key, the configured OMDb flow returns and applies reviewed results; absent the key, BLOCKED |  |
| #138 F | — | U-F | Episodes scroll-resume anchor | The same measurable non-end anchor and visible episode resume after refresh with End/Home, both sizes and three themes |  |
| #138 E35 | — | U-HC | LogViewer High Contrast comparison | Unedited populated and zero-entry Fatal pairs use 5-pixel sampling, rounded absolute delta below 0.01, and finish within 90 seconds |  |
| #138 | — | IDENTITY-POST | Landed identity binding | U/master identity and trees, landed installer hashes, bytes and identity-sensitive reruns are reconciled before any result is reported |  |

## 5. Per-test procedures

Evidence names use `<test-id>-<theme>-<window-size>-<what>.png`.

### T0: install and identity

1. Preflight default profile absence and the isolated settings and log paths.
2. Copy the exact Setup.exe to `C:\MM-Validation-U\candidate`.
3. Verify its SHA-256 and Authenticode status.
4. With maintainer approval, run Setup.exe from a non-elevated PowerShell session.
5. Wait for auto-launch and capture installer and first-screen evidence.
6. Confirm the app opens to the expected candidate state and that only the isolated settings and log paths are used.
7. Record the ProductVersion and source SHA from the maintainer's identity block.

PASS only if the package identity, source SHA, tree hash and installed product version match Candidate U. An instruction or first-run branch mismatch is not a fix-wave pass/fail without a finding-specific criterion.

### U-UP: preview.9 upgrade to 1.0.0

This test requires the approved preview.9 Setup from source `1d674fc83ee331791ecc4bfc86f12456489bf206` and its own clean disposable snapshot. Do not assign U-UP to a snapshot used for a prior T0 install; run U-UP either before T0 on a dedicated image or reset to a clean snapshot before step 1.

1. Preflight and confirm `%LOCALAPPDATA%\MediaMatch` and `%LOCALAPPDATA%\MediaMatch.Desktop` are absent before the preview.9 install.
2. Set `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` with the exact commands in section 3.3.
3. Copy the already-built preview.9 Setup to `C:\MM-Validation-U\preview9\<preview.9-Setup.exe>` exactly as supplied and record its full SHA-256. Compare it with `9974321C18DEB1DB7EF85BF0B0BE7E1752D43631DD8ED93F88D29874080A4C0F`. A difference means the installer is a different preview.9 build and must be recorded as such; never use the V5 installer. Run the approved preview.9 Setup from a non-elevated PowerShell session:

   ```powershell
   & 'C:\MM-Validation-U\preview9\<preview.9-Setup.exe>'
   ```

   Immediately after the preview.9 install, run and record `Test-Path "$env:LOCALAPPDATA\MediaMatch"`. If it returns `True`, record that as a preview.9 observation and do not count it against Candidate U in step 12.

4. Launch Media Match once, wait for first-run completion, open `Settings`, change exactly one disposable setting, and use `Settings > Save` or the visible Save action. Before upgrade, perform one disposable reviewed Copy, record its source and destination SHA-256 hashes, and record the journal/session and History entry identity. Close the app normally.
5. Record the `settings.json` SHA-256 and the complete install-root contents before upgrade:

   ```powershell
   Get-FileHash -Algorithm SHA256 -LiteralPath "$env:MEDIAMATCH_SETTINGS_DIR\settings.json"
   Get-ChildItem -LiteralPath "$env:LOCALAPPDATA\MediaMatch.Desktop" -Recurse |
     Select-Object FullName,Length,LastWriteTime
   Start-Process 'ms-settings:installed-apps'
   ```

6. Open Settings > Apps > Installed apps, search for `Media Match`, and record every matching row. The preview.9 install is not a pass until one preview.9 entry is visible and no other MediaMatch package entry is present.
7. Run `C:\MM-Validation-U\candidate\MediaMatch.Desktop-win-x64-Setup.exe` over the preview.9 install from a non-elevated PowerShell session:

   ```powershell
   & 'C:\MM-Validation-U\candidate\MediaMatch.Desktop-win-x64-Setup.exe'
   ```

   Expect Velopack's overwrite/repair confirmation; screenshot it and accept it. If it does not appear, record that as an observation. If it is cancelled or the install fails, U-UP is FAIL (BLOCKED only if policy prevents running Setup).

8. Wait for auto-launch and open `Settings`. Velopack is expected to preserve the changed setting exactly; record the observed value. Open History and require the pre-upgrade Copy entry to remain visible with the same session/record identity. Run Undo, require the copied destination to be removed, and require the original source SHA-256 to remain unchanged. Settings preservation here proves only that the isolated profile outside the install root is untouched, not that settings migrate.
9. Open Settings > Apps > Installed apps, search for `Media Match`. Velopack is expected to leave one Apps entry with version `1.0.0`; record every matching row and verify there is no preview.9 entry or duplicate Media Match entry.
10. Verify the install root has one current package:

   ```powershell
   Get-Content "$env:LOCALAPPDATA\MediaMatch.Desktop\current\sq.version"
   Test-Path "$env:LOCALAPPDATA\MediaMatch.Desktop"
   Get-ChildItem -LiteralPath "$env:LOCALAPPDATA\MediaMatch.Desktop" |
     Select-Object Name,FullName,Mode,Length
   Get-Item -LiteralPath "$env:LOCALAPPDATA\MediaMatch.Desktop\current\MediaMatch.App.exe" |
     Select-Object FullName,VersionInfo
   $sqVersion = "$env:LOCALAPPDATA\MediaMatch.Desktop\current\sq.version"
   Get-Content -Raw -LiteralPath $sqVersion
   ([xml](Get-Content -Raw -LiteralPath $sqVersion)).package.metadata.channel
   ```

   The listing is expected to show `current` plus Velopack's own files. Record the full listing and the full `sq.version` content verbatim, and record the `package/metadata/channel` element value as `<channel>` from the `([xml](Get-Content -Raw -LiteralPath $sqVersion)).package.metadata.channel` output. Require the installed `ProductVersion` to equal `1.0.0+<U SHA>` and `<channel>` to be `win-x64`. If `sq.version` is missing or empty, or is not parseable XML or has no `channel` element, record the empty/missing observation as observed and mark the channel subcheck `BLOCKED`, never PASS.

11. Record that there is no second install directory below `%LOCALAPPDATA%` and that no `%LOCALAPPDATA%\MediaMatch.Desktop.*` rollback sibling remains. Closing, relaunching and launching through the existing Start-menu/desktop shortcut must open the `1.0.0` app.
12. Uninstall from Settings > Apps > Installed apps > Media Match > Uninstall. Repeat the F-01 default-profile existence check from T17: account for the step 3 preview.9 observation and do not count a pre-existing `True` result against Candidate U. If the step 3 result was `False`, it must remain `False`; if it was `True`, record whether Candidate U changed that state. Only the isolated settings and logs remain, and the shortcut and installed app disappear.

PASS only when all expected observations hold: Velopack replaces rather than duplicates the install, the overwritten app remains one Apps entry at version `1.0.0`, ProductVersion and channel match, the isolated setting and pre-upgrade History/Undo identity remain usable with unchanged source bytes, the shortcut is present, one install directory/current payload remains with no rollback sibling, and Candidate U does not regress the step 3 F-01 profile observation during uninstall. The isolated-settings observation does not prove settings migration. A refused upgrade, a duplicate install, Apps entry or root, or lost settings or history is FAIL, never an uninstall-first pass.

### U-D: live log isolation and writer attribution

U-D is a separate live-workflow result. It does not replace F-07's provider-call check or either T17 uninstall case.

1. Use a fresh approved guest and distinct isolated settings and log directories. Before installation or launch, record the resolved override paths, then take a metadata-only baseline of both default paths. Do not inspect unexpected log contents or a real profile.
2. Start Microsoft Sysinternals Process Monitor before running Setup and auto-launch. Use a saved path filter named `Candidate-U-profile-paths` for path prefix `C:\MM-Validation-U\MediaMatch-profile` plus `%LOCALAPPDATA%\MediaMatch` and `%LOCALAPPDATA%\MediaMatch.Desktop`; retain that filter definition and a `.PML` capture with the evidence. Record process image, PID, parent, timestamp and destination metadata. Include the launcher, `MediaMatch.App`, helpers and any parallel CLI process; never dump process environment variables into evidence.
3. Launch Candidate U and wait for a normal startup log under `MEDIAMATCH_LOG_DIR`; record its metadata as the positive control. A missing expected log is not evidence that logging is isolated.
4. Run the live T4 workflow on disposable files: keyless TVmaze Match, reviewed Test Plan, Copy, Move and each corresponding Undo. Mark the phase boundary immediately before each startup, Match, plan, Apply, Undo and normal shutdown operation.
5. Throughout the run, record isolated-log creation and growth plus existence or write events under `%LOCALAPPDATA%\MediaMatch`, `%LOCALAPPDATA%\MediaMatch.Desktop` and any other non-isolated destination. Keep process and timestamp attribution for every event.
6. Exit normally, wait for log flush, and repeat the metadata comparison before opening Installed apps. Show the redacted isolated log destination and each observer phase, and explain override inheritance for the launcher and app from the observed destinations. Attribute every historical or reproduced unexpected write to a process and lifecycle stage. Attribute any change to a process; an unattributed change leaves that case BLOCKED.

Expected result: the expected app log exists under `MEDIAMATCH_LOG_DIR`; every observed intended write is attributable to the app, launcher or named helper; and no app log or other unintended profile write occurs outside the isolated profile. A wrong-path write is FAIL. A missing observer, missing positive log, incomplete trace or unresolved writer is BLOCKED; never infer isolation from absence of logged lines or from T17/F-07.

### U-FR: first-run onboarding and Home

Run this test on a fresh disposable image or after resetting to a clean profile. Do not combine the onboarding result with the empty-Home result.

1. Preflight `%LOCALAPPDATA%\MediaMatch` as absent.
2. Set the isolated profile variables and install Candidate U.
3. Launch it once.
4. Record the first screen by name and click path. The expected first screen is `First-run Settings`, with the `First-run welcome` banner and its visible `Go to Rename` button; click only that exact visible route to Rename.
5. In the onboarding state, require the accessible `Go to Rename` route and no requirement to add files before it is usable.
6. Start a separate clean launch and navigate directly to `Home`.
7. Require visible labeled `Add files` and `Add folder` actions, `MatchPreviewButton` and `RenameApplyButton` disabled, and workflow guidance that explains Add → Match → Review → Apply.
8. Capture at 100% and 200% text scale and in High Contrast.

PASS only if onboarding and Home are tested separately and both satisfy their own criteria. Do not call this PASS because onboarding alone opened or because Home alone existed.

### U-68: ambiguous-picker UIA cancel repetition

Issue #68 is only closeable with repeatable no-stall evidence.

1. Add the disposable ambiguous Office episode file at `C:\MM-Validation-U\media\The.Office.S01E01.1080p.mp4`.
2. Open the in-app console and enter exactly:

   ```text
   match "C:\MM-Validation-U\media\The.Office.S01E01.1080p.mp4" --episode-api tvmaze
   ```

3. Wait for `MatchRecoveryDialog` to show five choices or the exact current choice set.
4. Enumerate choices through UIA and record names for every attempt.
5. Cancel through UIA with exactly:

   ```powershell
   winapp ui invoke CloseButton -a '<MediaMatch.App PID>'
   ```

   If the selector does not resolve, record the `winapp ui inspect` tree; that attempt is BLOCKED, not PASS.

6. Wait 30 seconds. Record host PID, working set, UIA return, visible dialog state and command exit/status.
7. Repeat the complete `match` then UIA cancel cycle at least 10 times. Repeat with distinct disposable copies if needed, but do not change the app or install between attempts.
8. Record one row per attempt with attempt number, choice names, invocation result, elapsed seconds, exit status, inventory delta and whether the app remained responsive.

PASS only if every attempt in at least 10 consecutive attempts exits without stall, every choice has a distinguishable accessible name or is reported as a finding, no file changes occur, no rename plan is approved and the app remains responsive. Any stall, host freeze or non-responsive host in any attempt is FAIL. BLOCKED is used only when the UIA cancel cannot be invoked at all.

### U-B: console toggle and minimum-layout behavior

1. On the installed Candidate U build, start with the console closed and focus a stable Home control outside the console. Press `Ctrl+Shift+C` once. Record `CommandConsolePane` visibility and focus; the expected focus is `CommandConsoleInput`.
2. Type a disposable draft, press and hold the same chord long enough to produce key repeat, and record every visibility transition. One physical press may toggle once; auto-repeat must not toggle it again.
3. Release and re-press the chord. Confirm one close transition and focus returns to the stable control that owned focus before opening.
4. Re-open with `MainNavigationConsole`, move focus through `CommandConsoleToolbar`, `CommandConsoleInput`, `CommandConsoleClearButton`, `CommandConsoleCopyButton` and the navigation surface, and repeat the chord from each area. Record the visible state, final focus AutomationId or UIA Name and whether the draft is retained.
5. Open the keyboard-shortcuts modal with F1. While the modal remains open, press `Ctrl+Shift+C`; the console state must not change and focus must remain inside the modal. Repeat with an approved populated Expression/Preset editor if the maintainer makes one available.
6. Repeat steps 1-5 at default size and exactly 520×640 effective pixels (DIP). At the smaller size, populate Home with review rows, open the console, and verify nonzero usable review/drop surfaces, full List and console labels, unclipped focus rings and an operable console close route.
7. Capture UIA state and full-window evidence for every location, modal attempt, repeat attempt and size. Record the physical resolution and scale used to derive DIP.

Expected result: each non-repeat `Ctrl+Shift+C` press toggles exactly once, opening focuses `CommandConsoleInput`, closing restores the invoker/recorded prior focus, repeat events do not retoggle, an open modal suppresses the chord, and both sizes retain usable Home and console surfaces.

PASS only if all default and 520×640 cases meet the expected result. Any double toggle, focus loss, modal toggle, missing restored focus, clipped/unusable required surface or missed chord is FAIL. BLOCKED only when the required chord, focus query or effective-size measurement cannot be performed at all.

### U-39: real Explorer folder drop

Do not substitute synthetic storage-item dispatch, WinApp automation or a harness drop. Synthetic drop evidence is not U-39.

1. Create `C:\MM-Validation-U\media\drop-folder` and place at least one supported media file, one unsupported file and one empty subfolder inside it.
2. Open Media Match Home and leave no files loaded.
3. Open Windows Explorer and navigate to `C:\MM-Validation-U\media`.
4. Drag `drop-folder` from Explorer with the left mouse button and drop it on the Home source/add/drop surface.
5. Require the supported file to appear and no duplicate path entry. For unsupported-only input and for the dropped empty folder, require the warning and terminal status `No new supported media files were found in the dropped items.` and no loaded-row change. A zero-path batch, if Explorer reports one, instead uses the terminal status `No files or folders were found in the dropped items.`; either status must accompany no loaded-row change.
6. Repeat with an empty folder and then with a mixed file/folder selection from Explorer.
7. Capture Explorer and app screen evidence, file inventory before/after, and exact visible counts.
8. If the maintainer cannot physically drag using Explorer or the harness cannot deliver a real OS drag, mark U-39 BLOCKED. UI automation or synthetic storage-item drop is insufficient.

PASS only if all three drops (mixed folder, empty folder, mixed selection) produce the step 5 result with matching visible counts and no duplicates. Any missing supported file, silent drop or duplicate entry is FAIL. A synthetic drop is BLOCKED, never PASS.

### U-NAR: Narrator speech

UIA pass/fail and Narrator pass/fail are separate.

1. On the second Windows 11 PC, press `Win+Ctrl+Enter` to start Narrator. Use default verbosity.
2. Open Media Match and navigate to `Rename`.
3. Put focus on the file list.
4. Before running this test, require the section 3.3 count command to have returned exactly `500`. Use the exact Add folder click path to add `C:\MM-Validation-U\media\500-files`.
5. Listen once and record the exact spoken phrase and count for the load. The expected phrase is `Rename: 500 file(s) loaded`.
6. Select all sources, remove the selection or use the exact Clear action, and listen once. The expected phrase is `Rename: No files loaded. Add files to begin.`
7. Repeat load and clear once without restarting the app.
8. Stop Narrator with `Win+Ctrl+Enter`.
9. Save a verbatim transcript or audio capture and include timestamps.

PASS only if every load and clear is spoken once with no per-file burst and no duplicate/double phrase. Silence or double speech fails U-NAR. Do not infer speech from UIA events.

### U-OMDB: maintainer-only OMDb test

1. Stop if the maintainer has not supplied a real OMDb key. Do not enter a placeholder; mark U-OMDB BLOCKED and continue other tests.
2. The maintainer enters the key only through `Settings > Providers > OMDb API key` (`SettingsOmdbApiKey`).
3. Close Settings, open `Home`, and choose the OMDb datasource (`DatasourceOmdbTvMenuItem`).
4. Add a known disposable OMDb movie/TV fixture approved by the maintainer and run Match.
5. Record the configured provider, displayed result, exact reviewed destination and provider identity; do not copy the key or any key-shaped text into evidence.
6. Apply only a reviewed plan, verify destination bytes and hash, verify source handling, and record the undo entry.
7. Remove the key after the test with `Clear OMDb API key` (`SettingsClearOmdbApiKey`) and `Save settings`; record whether the OMDb datasource item still appears.
8. Never print the key or write it to settings/log evidence; capture no screen showing the key field populated. No real key is available means BLOCKED, never PASS.

PASS only if the maintainer-supplied key is accepted without disclosure, Match returns and applies the reviewed OMDb result, provider identity and reviewed destination are correct, destination and source handling match the plan, undo is recorded and usable, and clearing the key removes the populated datasource state. FAIL if the configured flow is unusable, returns the wrong identity/destination, mutates outside the reviewed plan, does not provide usable undo, or leaves the OMDb datasource available after the key is cleared. Missing real-key access is BLOCKED, not PASS.

### U-F: Episodes scroll-resume anchor

1. Use an approved disposable series fixture or approved live source with enough populated episode rows to scroll. Open Home's Episodes surface, select the series, and use `FindEpisodesButton` until `EpisodeResultsScrollViewer` and `EpisodeGroupsList` contain the populated result.
2. Run the complete procedure at default size and exactly 520×640 effective pixels (DIP), in Light, Dark and the approved High Contrast Aquatic theme.
3. For each of the six combinations, focus `EpisodeResultsScrollViewer`, record its UIA ScrollPattern `VerticalScrollPercent` (or an approved equivalent measurable percentage) and the first fully visible episode code/title as the anchor.
4. Press End and Home; record the resulting percentages and visible rows. Then return to a non-end anchor between 25% and 75% and record its percentage and episode identity.
5. Invoke `FindEpisodesButton` again for the same query to refresh the result. After the view resumes, record the new percentage and first fully visible episode code/title. The expected result is the same episode anchor with an absolute vertical-percentage difference no greater than 1 point; reaching 0% or 100% alone does not prove resume.
6. Verify the focused scroll region remains visibly focused and that the focused row can be reached by keyboard. Capture the UIA properties, percentage values, visible anchor and full window for every combination.

PASS only if all six size/theme combinations preserve the same non-end episode anchor within 1 percentage point, and End/Home plus visible focus work. Any anchor reset, different episode, unmeasurable drift, missing focus ring or unusable scroll region is FAIL. BLOCKED only when no approved populated result is available or neither ScrollPattern nor an equally measurable position signal can be captured.

### U-HC: LogViewer High Contrast paired comparison

The [0.03 V4/V5 result](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7778829985) and [separate zero-entry Fatal-pair requirement](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7782537465) are the source controls. The retained V4/V5 populated comparison remains a historical FAIL at rounded absolute delta `0.03`. Keep that identity and result; never relabel V5 as U.

1. Use the same approved High Contrast theme, display scale, window size and deterministic populated log sequence for the retained reference frame and Candidate U. Open `LogViewerButton`, then `DiagnosticsLogsTab`.
2. Capture the approved reference and U as unedited full-window images. Do not crop, rescale, annotate or composite before measurement. Record the exact candidate labels; V4 and V5 remain V4 and V5.
3. Sample both images on the same 5-pixel grid. Compute the absolute sampled pixel-difference ratio as the delta, round to two decimal places, and require the populated pair's rounded absolute delta to be less than `0.01`. Stop and record a timeout if the capture or comparison exceeds 90 seconds.
4. Select Fatal in `DiagnosticsLevelFilter` on a fresh isolated profile with zero Fatal entries, verify the visible count is zero, and repeat steps 1-3 for the zero-entry full-window pair.
5. Retain both raw pairs, identities, dimensions, pixel-grid definition, exact unrounded and rounded values, elapsed seconds and the approved comparison result. The historical populated V4/V5 delta `0.03` is evidence history only, not a Candidate U result.

Expected result: the labeled Candidate U populated pair and zero-entry Fatal pair each produce a rounded absolute delta below `0.01` within 90 seconds, with complete unedited full-window evidence. A delta of `0.01` or greater, any crop/identity substitution or a comparison over 90 seconds is FAIL. A missing approved reference, unavailable High Contrast capture, inability to perform the required sampling, or no zero-entry Fatal state is BLOCKED.

### T17: uninstall profile check from #182

Run the absent-profile case and a seeded-profile case on a fresh disposable image.

1. Before installation, confirm the default profile is absent.
2. Set `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` to separate disposable paths.
3. Install Candidate U, launch once, exit normally and verify the default profile stays absent.
4. Before Uninstall, start Microsoft Sysinternals Process Monitor with the same saved `Candidate-U-profile-paths` filter used by U-D.
5. Open Settings > Apps > Installed apps > Media Match > Uninstall.
6. For immediately before uninstall, while removal is visible and after the installed directory disappears, record existence and directory creation/last-write metadata. At each point record the remover and hook process image, PID and parent (Velopack `Update.exe` and any app uninstall-hook process), and whether each wrote under the isolated or default paths. Record the same three observation points for the seeded case. Show override inheritance from the observed destinations, not from environment dumps.
7. Verify the installation and shortcut are removed.
8. Verify the isolated settings and undo history remain.
9. Reset the disposable image. Only for this T17 seeded case, pre-seed the disposable `%LOCALAPPDATA%\MediaMatch` with synthetic sentinel files.
10. Record only sentinel names, lengths, creation/last-write timestamps and the directory creation/last-write timestamps.
11. Repeat installation and removal with the same observer and saved filter. The seeded directory and all recorded sentinel and directory metadata must remain unchanged before, during and after uninstall.

Keep separate evidence rows for the absent-profile and synthetic-seeded cases. For the absent case, any default-profile creation is FAIL. For the seeded case, any sentinel or recorded directory-metadata change is FAIL. Attribute any change to a process; an unattributed change leaves that case BLOCKED. Missing pre-install, during-uninstall or post-uninstall observation makes only that case BLOCKED; never substitute the other case. PASS only when both cases independently meet their criteria. Never inspect or delete a real profile.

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
5. The rendered titlebar shows the packaged Media Match brand mark, caption and navigation controls crisply at normal and high DPI in Light, Dark and High Contrast; no taskbar or splash capture substitutes for it.
6. With at least eight approved paired review rows, verify at least eight complete paired rows are visible in the original 703-physical-pixel viewport at 150% scaling. Record pairing, safe preselection and keyboard selection across the tested widths; four visible pairs reproduce the prior density limitation and FAIL this criterion.
7. Open About and the F1 keyboard-shortcuts dialog; record displayed shortcuts, modal focus, disabled Apply state and the sanitized version/environment copy controls.

This smoke does not replace the Candidate U focus and live-region procedures.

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

### T7b: preview.7 template safety acceptance

Repeat section 4 of `docs/releases/windows-0.3.0-preview.7-acceptance.md` with the exact Candidate U build, an explicit per-media template and an explicit disposable output root.

1. Use an approved local NFO/metadata fixture, labeled `local`, whose provider metadata contains hostile titles with `..` and `CON`. The hostile title fixtures come from this approved local fixture, not from an external or unapproved source. Preview twice and require the same contained destination each time. Each named warning must identify the unsafe field/token that caused deterministic sanitization. A missing fixture is `BLOCKED`.
2. Test an unknown token and a missing required token. Require an actionable warning that names the token and category; require Apply to be unavailable and the inventory and History to remain unchanged.
3. Save an invalid custom template, preview it and require a visible actionable invalid-template diagnostic, no applicable plan and unchanged inventory and History.
4. Use an approved multi-disc music fixture. Preview only: require valid, contained proposed names but make `Warnings[0]` the actionable reason the item is not apply-ready; Apply must be unavailable and the inventory must remain unchanged. A missing approved fixture leaves this subcase BLOCKED without converting the other template checks to PASS.
5. Mixed-root refusal subcheck: configure the Settings Movies root to differ from the TV root, select no preset with an `OutputFolder` (a preset output folder overrides the roots and is not refused), and load one movie item plus one episode item in the same Home batch. Record the refusal text `Match error: Movies and TV files require different output roots. Select a preset output folder or process each media type separately.`; do not report mixed-root support.

PASS only if the sanitization, unknown/missing-token and invalid-template cases independently meet the stated result, the approved multi-disc preview remains not apply-ready through `Warnings[0]` with no inventory or History mutation, and the distinct-root batch under the stated preconditions is refused with the exact text recorded.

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

### T16: bounded long console stream

Repeat Candidate S's long console stream on the exact Candidate U install. This procedure is separate from the 500-file live-region checks.

1. Create 10,500 supported synthetic files under a disposable path:

   ```powershell
   New-Item -ItemType Directory -Force `
     'C:\MM-Validation-U\media\10500-files' | Out-Null
   1..10500 | ForEach-Object {
     Set-Content -LiteralPath (
       'C:\MM-Validation-U\media\10500-files\Stream.S01E{0:00000}.mkv' -f $_
     ) -Value 'x'
   }
   ```

2. Require the fixture count to be exactly `10500`, open `CommandConsolePane`, and run `scan "C:\MM-Validation-U\media\10500-files" --recursive`.
3. While output is streaming, record at least one progress sample after 10,000 files have been emitted, the host responsiveness, and the visible output count. Continue to follow at the bottom for part of the stream and record that new progress appears without manual scrolling.
4. Scroll away from the bottom while the command is still producing output. Verify the viewer does not force the user back to the end; then return to the bottom and verify following resumes.
5. Require final status `Command status: Completed (exit 0)`, bounded retention with the full text `1000 entries shown; N older entries discarded.`, a discarded-entry count that accounts for the older events, and unchanged media/output inventories. Record the exact final retention text.
6. Invoke `CommandConsoleCopyButton`, verify the copied text contains 1,000 retained lines in their displayed order, then invoke `CommandConsoleClearButton` and require `0 entries shown.` The command's final result and copy result must be retained in evidence before Clear.

PASS only if at least 10,000 events are observed, retention remains bounded at 1,000, scroll-away is preserved, bottom following resumes, final exit 0 is visible, the 1,000 retained lines copy in order, Clear shows zero entries, and no media/output inventory changes occur. A missing stream, forced scroll during scroll-away, non-responsive host, retention failure, missing final result or unusable Copy/Clear is FAIL. BLOCKED only when the synthetic stream cannot be produced at all.

### F-07: positive-control-to-zero-delta provider count from #187

Use a local counting provider or capture the provider HTTP request log.

1. Run Match for Breaking Bad S01E01.
2. Require at least one counted search or fetch event. A zero baseline means BLOCKED, not PASS, because the counter's positive control did not run.
3. Record the expected identity: series `Breaking Bad`, season `1`, episode `1`, title `Pilot`, provider identity TVmaze `169`. The positive signal must come from a verified provider HTTP request log or an approved counting provider that covers the relevant searches/fetches and yields a positive Match count for each fresh Copy and Move trial. `MEDIAMATCH_DEBUG=1` alone is insufficient.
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

Do not infer provider behavior from missing telemetry, absent debug lines or a zero/no-count result. No positive provider-call signal means BLOCKED, even if files rename successfully.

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

### Native-evidence issue traceability

| Issue | Procedure(s) | Result row(s) |
|---|---|---|
| #29 | T7, T7b, T2a-T2g, T5a, T6/T6b and T13b | T7, T7b, T2a-T2g, T5a, T6/T6b, T13b |
| #35 | T0, U-FR, T1, T2 and T11 | T0, U-FR, T1, T2, T11 |
| #37 | T2 rendered-brand/titlebar criterion | T2 |
| #39 | U-39 real Explorer drops | U-39 |
| #41 | T4, F-07 and U-D | T4, F-07, U-D |
| #44 | U-B, T12, U-NAR and T16 | U-B, T12, U-NAR, T16 |
| #46 | U-B, T16 plus T5/T6 host-equivalence walkthrough | U-B, T16, T5, T6 |
| #47 | T4/F-07, U-D, T5, T6, T12 and U-NAR | T4, F-07, U-D, T5, T6, T12, U-NAR |
| #61 | T2 minimum-size/titlebar criteria and U-B | T2, U-B |
| #68 | T6 and U-68 | T6, U-68 |
| #69 | T2/T4, U-B, U-D, U-F, U-HC and U-39 plus the exact identity row | T2, T4, U-B, U-D, U-F, U-HC-populated, U-HC-fatal-zero, U-39, IDENTITY-POST |
| #73 | T2 paired-density check, T4 and T5a | T2, T4, T5a |
| #74 | T4, T7, T2a-T2g, T5a, T6/T6b, T10 and T13b | T4, T7, T2a-T2g, T5a, T6/T6b, T10, T13b |
| #86 | T2 About/shortcuts check, U-B and U-NAR | T2, U-B, U-NAR |
| #138 | IDENTITY-POST plus U-UP, U-D, U-B, U-F, U-HC, T16, T17-absent and T17-seeded | IDENTITY-POST, U-UP, U-D, U-B, U-F, U-HC-populated, U-HC-fatal-zero, T16, T17-absent, T17-seeded |
| #167 | T12 and U-NAR announcements plus U-F scroll/focus evidence | T12, U-NAR, U-F |
| #179 | T17-absent and T17-seeded | T17-absent, T17-seeded |
| #180 | T5 help aliases | T5 |
| #181 | T9 and T10 focus recovery | T9, T10 |
| #42 | T4, T5, U-B, F-07 and U-OMDB | T4, T5, U-B, F-07, U-OMDB |

Each issue remains open until its linked evidence rows exist for the exact landed identity; this table is coverage, not a verdict.

## 6. Items intentionally not fixed or not yet retested

The following are known, but are not Candidate U fix targets:

| Item | Why Scout must not report it fixed | Scout action |
|---|---|---|
| F-04 first-run onboarding | The Candidate S instruction compared onboarding to Home; onboarding and Home are separate states | Test onboarding and Home separately as U-FR |
| F-05 diagnostics version format | Candidate S showed full ProductVersion in diagnostics; this is a contract question, not a fix-wave defect | Record the exact build contract; do not report F-05 as a regression |
| F-06 console timing | Candidate S measurements included driver and sampling overhead and did not establish app slowdown | NOT RUN unless a separate release gate asks for isolated timing |
| F-10 OMDb visibility | It was an observation and remains a separate maintainer/credential decision | Retest only as U-OMDB; BLOCKED with no real key |
| T3 console toggle | Candidate S could not isolate app latency from driver and sampling overhead | NOT RUN unless the maintainer explicitly requests the original T3 timing exercise; then use the coordinator runbook wording and record that no Candidate U regression verdict is implied |
| T13 Explorer drag-and-drop | Harness cannot prove real Explorer drag; no fix is present | BLOCKED unless the maintainer drags by hand |
| T14 Narrator and UIA | No speech or independent audio evidence can be inferred | BLOCKED if there is no audio; verify the UIA portions separately |
| T15 real OMDb | No real credential or live OMDb lookup is available | Represent as U-OMDB; BLOCKED for credential-dependent work |
| Hostile titles and multi-disc metadata | Candidate S lacked a working metadata route | BLOCKED unless a disposable NFO or metadata fixture is approved |
| macOS/Linux native GUI | Candidate U native scope is Windows 11 for this run | NOT RUN |
| #190 same-file spelling residual | The merged #186 fix does not resolve 8.3 short names, junctions or symlinked directories, drive-letter versus UNC spellings or all `\\?\` forms | NOT A Candidate U regression: Copy remains no-clobber fail-safe; only a legacy undo record naming one file through two such spellings retains residual risk |
| #191 focus-hardening follow-ups from #185 | #191 is open and not fixed in Candidate U | Do not report #191 as passed |
| #195 ConflictDialog unreachable | #195 is open and not fixed in Candidate U | Do not report #195 as passed |
| Kobayashi N6 cancelled selection | Cancelled rows remain checked while Apply is disabled until a fresh Match/preview | Record this as an accepted UX limitation; T6 must verify guidance and Apply state, not count it as already organized |

F-09 automatic Match focus and D-36 History revert are covered by #185. A transient title-bar focus before the final settle is not a pass if the final settled focus is wrong.

## 7. Evidence and reporting format

Reuse the Candidate S evidence layout:

```text
docs/validation/<candidate-u-report-directory>/
  README.md
  observations.json
  evidence-redacted.zip
  manifest.sha256.txt
```

### README identity block

```text
Candidate: U
Source SHA: <40 hex>
Tree Hash: <40 hex>
Setup SHA-256: <64 hex>
Full NUPKG SHA-256: <64 hex>
Authenticode: <NotSigned expected>
Channel: win-x64
Package ID: MediaMatch.Desktop
Setup Name: MediaMatch.Desktop-win-x64-Setup.exe
ProductVersion: <after install>
Windows: <winver build>
Display: <resolution and scale>
Start UTC: <timestamp>
```

### observations.json layout

Reuse Candidate S step IDs. At minimum, publish:

```json
{
  "candidate": "U",
  "source": "<40 hex>",
  "tree": "<40 hex>",
  "productVersion": "<installed product version>",
  "installer": {
    "sha256": "<64 hex>",
    "bytes": 0,
    "authenticode": "NotSigned"
  },
  "fullPackage": {
    "sha256": "<64 hex>",
    "name": "<coordinator-recorded exact full nupkg name>"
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

## Evidence for the independent designer

The independent designer's verdict must be bound to the exact Candidate U source SHA, Setup SHA-256, tree hash and installed product version. Capture and preserve the following, with no key material:

1. The evidence `README.md` identity block containing Candidate U, source SHA, tree hash, Setup SHA-256, full NUPKG SHA-256, package name, channel, package ID, product version, Windows build and display scale.
2. The public `observations.json` with step-level PASS/FAIL/BLOCKED/NOT RUN outcomes, source/tree fields, installer and full-package fields and each relevant result reason.
3. Screenshots of every tested state at 100% and 200% text scale: at minimum T1 empty Home, U-FR onboarding and clean Home, T2 theme/size states, T9 recovery, T10 History, T12 load/clear, U-UP upgrade and U-FR first-run states. Include the U-B console/focus/modal/repeat states, U-F episode scroll-resume states and U-HC raw full-window pairs listed in item 8. For T2, T9, T10, T2a-T2g and T6/T6b, also capture Aquatic and Desert where the runbook says High Contrast.
4. Window-size metadata and one screenshot for default, minimum 520x640 effective pixels (DIP) and maximized when supported. Include physical resolution and DPI.
5. UIA tree excerpts for names, roles, AutomationIds, enabled states and visible text for the tested controls. For T12/U-NAR live-region states, include `StatusMessageText`, event id `20024`, `UIA_LiveSettingPropertyId` and the exact value `1 (Polite)`.
6. A Narrator transcript or audio capture for U-NAR and T12, with timestamps and exact verbatim phrases. UIA evidence alone is not Narrator evidence.
7. The exact `git diff --stat e166e7fb4c88bc61198df651bff968f96964a323 <candidate> -- src` output and the source/tree verification output.
8. For U-D, before/during/after observer timestamps, process/PID/parent attribution and redacted isolated-log metadata. For U-B and U-F, the exact AutomationIds, focus owner and measured scroll percentages. For U-HC, both raw full-window pairs, dimensions, 5-pixel sampling definition and rounded/unrounded values.
9. The redacted ZIP and manifest, with only public README, observations JSON and redacted evidence; application binaries and raw logs are excluded.

BLOCKED items are reported as `BLOCKED`, not passed. In particular, U-39 is BLOCKED without a real Explorer folder drop, U-OMDB is BLOCKED without a real maintainer key, U-68 is not passed if fewer than 10 repeatable UIA cancellations succeed, and U-NAR is BLOCKED or FAIL rather than PASS without a human/Narrator transcript or audio.

Scout/human-watched evidence does not itself issue independent designer sign-off. Kobayashi must review the SHA-bound evidence and may issue an explicit exact-build verdict through either the hosted repository gate (schema `.github/schemas/ux-designer-signoff.schema.json`) or the maintainer-approved D-Q8 route. Only an explicit exact-build Kobayashi verdict through one of these routes satisfies the gate. A D-Q8 verdict is recorded as such and is never presented as a trusted hosted artifact. Hosted `MISSING_SIGNOFF` is not success. The hosted route still requires `head_sha` and the independent reviewer fields defined in that schema; a host or screenshot is not sign-off.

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
| T7b | NOT RUN |  | `..`/`CON`, unknown/missing token, invalid template, multi-disc preview-only safety and mixed-root refusal |
| T9 | NOT RUN |  |  |
| T10 | NOT RUN |  |  |
| T11 | NOT RUN |  |  |
| T12 | NOT RUN |  |  |
| T16 | NOT RUN |  | At least 10,000 events, 1,000-entry retention, scroll-away/follow, final result, Copy and Clear |
| T13 | NOT RUN |  | Use BLOCKED if a real Explorer drag is attempted but unavailable |
| T13b | NOT RUN |  |  |
| T14 | NOT RUN |  | Use BLOCKED if speech/audio evidence is unavailable |
| T15 | NOT RUN |  | Use BLOCKED when the maintainer does not provide a real credential |
| T17-absent | NOT RUN |  | Absent-profile installation and removal case only |
| T17-seeded | NOT RUN |  | Synthetic-seeded installation and removal case only |
| U-UP | NOT RUN |  | Preview.9 upgrade; BLOCKED only if preview.9 cannot be installed or policy prevents Setup; a duplicate entry is FAIL |
| U-D | NOT RUN |  | Separate before/during/after log-routing and writer-attribution result |
| U-FR | NOT RUN |  | Onboarding and Home are separate checks |
| U-68 | NOT RUN |  | Require at least 10 UIA cancel outcomes |
| U-B | NOT RUN |  | Chord, focus, modal suppression, repeat and 520×640 DIP evidence |
| U-39 | NOT RUN |  | Use BLOCKED unless a real Explorer folder drop is performed |
| U-NAR | NOT RUN |  | Use BLOCKED or FAIL unless Narrator audio/transcript exists |
| U-OMDB | NOT RUN |  | Use BLOCKED when the maintainer does not provide a real key |
| U-F | NOT RUN |  | End/Home, anchor resume, both sizes and all three themes |
| V4/V5 historical HC | FAIL | Prior approved E35 evidence | Historical populated delta 0.03; retain identity; not Candidate U |
| U-HC-populated | NOT RUN |  | Candidate U populated pair; 5-pixel rounded delta must be below 0.01 within 90 seconds |
| U-HC-fatal-zero | NOT RUN |  | Candidate U zero-entry Fatal pair; 5-pixel rounded delta must be below 0.01 within 90 seconds |
| F-07 | NOT RUN |  |  |
| IDENTITY-POST | NOT RUN |  | STOP if master differs from U; otherwise require release-workflow installer equality or all identity-sensitive reruns |

Do not add subcheck PASS counts as additional test PASS counts. Report step-level verdicts first, then finding status.

The Candidate S all-step baseline was 12 PASS, 6 FAIL and 5 BLOCKED. Candidate U verdicts must reflect only the exact candidate package, source SHA and tree hash recorded above. BLOCKED items remain not passed.

# Media Match 0.3.0-preview.7 acceptance checklist

This checklist gives the maintainer ordered native, external or decision steps.
It does not record a pass and does not claim issue closure. Complete only the
applicable steps on the exact candidate revision.

Use disposable media and isolated settings. Never place API keys, tokens,
authorization headers or credential-bearing URLs in issue comments, logs or
screenshots. Replace real values with `<REDACTED>`.

## Evidence setup

- Record the exact package commit and SHA-256 values; do not substitute the
  branch base commit.
- Candidate: `MediaMatch.Desktop-win-x64-preview-Setup.exe` (0.3.0-preview.7,
  build commit `3e412475cc3a4e80928d4401ab50de70ff85a8df`); record its local path
- Setup SHA-256: `ED71E2934D508131E8B379387707B755B4736A38FA353512BC2930246B9E3AEB`
- Test host: `<WINDOWS_VERSION_AND_BUILD>` or `<OS_RUNTIME>`
- Evidence directory: `<EVIDENCE_DIRECTORY>`
- Backup `%LOCALAPPDATA%\MediaMatch\settings.json` before native testing.
- Report `PASS`, `FAIL` or `BLOCKED`, the exact revision, commands/UI path,
  observed result, remaining blocker and redacted evidence.

The unsigned Velopack installer requires explicit maintainer consent on a
Windows 11 host. Windows Sandbox deployment is blocked by Application Control.
Normal installs of earlier previews worked. Do not change policy or security
controls.

## Closed issues; no maintainer action

No action is required for:

- [#6 Dependency matrix](https://github.com/swigerb/MediaMatch/issues/6)
- [#10 File safety and rollback](https://github.com/swigerb/MediaMatch/issues/10)
- [#12 No-clobber clone and race coverage](https://github.com/swigerb/MediaMatch/issues/12)
- [#15 Interruption and recovery](https://github.com/swigerb/MediaMatch/issues/15)
- [#18 Wrong-season and unrelated-title calibration](https://github.com/swigerb/MediaMatch/issues/18)
- [#22 Live JSON shape implementation](https://github.com/swigerb/MediaMatch/issues/22)
- [#26 AniDB implementation](https://github.com/swigerb/MediaMatch/issues/26)
- [#30 Case-only rename safety](https://github.com/swigerb/MediaMatch/issues/30)
- [#32 Documentation and README command checks](https://github.com/swigerb/MediaMatch/issues/32)
- [#48 Wikidata movie provider](https://github.com/swigerb/MediaMatch/issues/48)

## Ordered native and maintainer walkthrough

Run native Windows items in this order when possible.

### 1. [Issue #11: Apply exact GUI preview](https://github.com/swigerb/MediaMatch/issues/11)

1. Launch the installed app.
2. Load three owned disposable episode files.
3. Match and review one Copy plan and one Test plan; do not apply production media.
4. Apply the reviewed Copy plan.
5. Inventory the source/destination paths and hashes.
6. Verify Apply performs no extra metadata/provider lookup and undo returns the
   exact selected files.

Evidence: before/after inventory, reviewed-plan screenshot, hash comparison,
provider lookup count and undo record. Report in **#11**.

### 2. [Issue #16: Preserve settings and recovery](https://github.com/swigerb/MediaMatch/issues/16)

1. Back up a test settings file containing Plex, Jellyfin, LLM, presets and theme.
2. Change only theme and save.
3. Confirm unknown and unrelated fields remain.
4. Lock a separate test settings file and attempt save/retry.
5. Seed a corrupt settings file and launch once.
6. Complete two independent updates and interrupt one save.

Evidence: redacted before/after settings, lock/retry and corrupt-file captures,
save success/failure text and read/decrypt/lock log excerpts. Report in **#16**.

### 3. [Issue #25: Native log-viewer redaction](https://github.com/swigerb/MediaMatch/issues/25)

1. Configure a synthetic marker secret
   `MEDIAMATCH_SYNTHETIC_SECRET_MARKER`; never use a real credential.
2. Trigger captured 429 and 503 provider errors.
3. Open `LogViewerDialog`, search for the marker and export/copy visible text.
4. Run real available provider exception paths with the synthetic marker.
5. Exercise CLI/config set, get and list output.

Evidence: native log-viewer screenshot/text, CLI stdout/stderr/config output,
exception text and proof the marker is absent from every sink. Report in
**#25**.

### 4. [Issue #29: Human template acceptance](https://github.com/swigerb/MediaMatch/issues/29)

1. Configure explicit per-media templates and disposable library/output roots.
2. Preview and apply one movie and episode naming case. Preview a multi-disc
   music naming case only; it must fail closed with the actionable not-apply-ready
   reason shown as the first warning, `Warnings[0]`.
3. Run the same organization against the resulting paths again.
4. Test titles containing `..` and `CON`; confirm contained destinations and
   warnings name the unsafe token and sanitize deterministically.
5. Test unknown/missing required tokens and an invalid custom template.
6. Confirm music multi-disc names are valid for preview but remain
   not-apply-ready: the first warning, `Warnings[0]`, is the actionable reason
   and no apply is offered.

Evidence: configured-template capture, preview text, first/second-run
inventories, sanitization warning text, invalid-template text and unchanged
multi-disc music inventory. Report in **#29**.

### 5. [Issue #35: First-run Home and workflow](https://github.com/swigerb/MediaMatch/issues/35)

1. Start from a fresh test profile.
2. Verify footer/About version and exact package build.
3. Capture Add files, Add folder, Match and reviewed Apply states.
4. Repeat at default, minimum effective `520x640` and maximized sizes.
5. Test Light, Dark and native High Contrast.
6. Test keyboard Tab/Enter, tooltips/automation names and Narrator.

Evidence: screenshots or recording, UI Automation/Narrator text, keyboard
capture and exact package/build identity. Report in **#35**.

### 6. [Issue #37: Rendered titlebar branding](https://github.com/swigerb/MediaMatch/issues/37)

1. Launch the installed app.
2. Capture the titlebar, taskbar icon and installer splash.
3. Test titlebar drag, caption buttons, navigation toggle and keyboard activation.
4. Repeat in Light, Dark and High Contrast.

Evidence: full-resolution theme screenshots, drag/button recording,
automation-name capture and any BLOCKED visual element. Report in **#37**.

### 7. [Issue #39: Explorer folder drag and drop](https://github.com/swigerb/MediaMatch/issues/39)

1. Drop a supported folder onto empty and populated Home surfaces.
2. Test mixed files/folders, duplicate paths, unsupported files and empty input.
3. Check overlays, splash surfaces and intercepting targets.
4. Confirm canceled or unsupported drops do not mutate files.

Evidence: screen recording, before/after inventory, unsupported-input capture
and overlay target evidence. Report in **#39**.

### 8. [Issue #44: Native console accessibility](https://github.com/swigerb/MediaMatch/issues/44)

1. Open the native console in Light, Dark and High Contrast.
2. Capture minimum/narrow, default and maximized layouts and display scaling.
3. Test Tab, Enter, Up/Down, Clear, Copy Output and pane collapse.
4. Run Narrator across severity, filename diffs, toolbar and progress.
5. Run or capture a 10,000-event synthetic stream if the pane is present.

Evidence: screenshots/UI Automation tree, Narrator transcript, keyboard
recording and 10,000-event/bounded-retention capture. Report in **#44**.

### 9. [Issue #46: Windows native console and GUI mutation](https://github.com/swigerb/MediaMatch/issues/46)

1. Open the native pane by navigation and keyboard shortcut.
2. Run `scan`, live metadata `match` and `dry-run` on disposable files.
3. Review exact old/new names and apply explicitly.
4. Verify filesystem, hashes and undo.
5. Repeat Enter, concurrent console/GUI requests and host teardown.
6. Toggle the pane and verify focus, accelerator collisions and `Ctrl+Z`.
7. Compare terminal `mediamatch` output for the same inputs.

Evidence: installed-Windows 11 recording, exact name/progress capture,
inventory/hash/undo evidence, terminal output and repeated/concurrent/cancel
log excerpts. Report in **#46**.

### 10. [Issue #43: Maintainer parity decision](https://github.com/swigerb/MediaMatch/issues/43)

1. Run each shared command vector through companion argv and native
   tokenization: `scan`, `match`, `match --detect-only`, `rename`, help,
   provider selection, recursion, dry-run and JSON.
2. Verify existing `--format json`, exact-ID/provider selection,
   `--save-plan`, `--plan --yes` and shell argv compatibility or approved
   deprecation text.
3. Verify `match` remains metadata lookup by default.
4. Post the maintainer decision preserving approved compatibility paths.

Evidence: command/help text, argv and native vector capture, compatibility
matrix and maintainer comment. Report in **#43**.

### 11. [Issue #45: Clean-machine six-RID smoke](https://github.com/swigerb/MediaMatch/issues/45)

1. Pin preview.7 revision and archive hashes.
2. On approved clean environments, run Windows x64, Windows ARM64, Linux x64,
   Linux ARM64, macOS x64 and macOS ARM64 packages.
3. Run help, version, offline scan/dry-run and an authorized apply against
   disposable NFO/XML metadata.
4. Confirm the CLI runs without the GUI/Velopack/Store app.
5. Capture JSON stdout separately from stderr and verify exit codes.

Evidence: RID matrix, exact archive names/hashes, OS/runtime versions,
stdout/stderr/JSON, hash/inventory and undo evidence. Report in **#45**.

## External and special-hardware evidence

### [Issue #20: ReFS clone](https://github.com/swigerb/MediaMatch/issues/20)

1. Obtain an approved ReFS volume.
2. Run real temporary-file hardlink tests and `[ReFsFact]`.
3. Exercise clone success and duplicate behavior.
4. Verify volume/drive probes return actionable diagnostics.
5. Stop if overwrite/rollback safety from #12 is not present.

Evidence: runner OS and volume type, `[ReFsFact]` output, clone inventory/hash
and native diagnostic excerpt. Report in **#20**.

### [Issue #23: Credentialed OpenSubtitles quota](https://github.com/swigerb/MediaMatch/issues/23)

1. Use an authorized credentialed test account.
2. Exercise supported language codes, format fallback and existing-file behavior.
3. Verify authenticated and anonymous quota behavior.
4. Never retain the credential or a download URL containing it.

Evidence: redacted provider response, quota result, destination inventory,
safe variant names and log excerpt. Report in **#23**.

### [Issue #41: Live TVMaze and fresh-profile CLI/GUI](https://github.com/swigerb/MediaMatch/issues/41)

1. Create a fresh no-key profile.
2. Run `Breaking.Bad.S01E01.1080p.mkv` through TVMaze.
3. Review exact show/season/episode/title/destination.
4. Apply to owned disposable media and verify bytes and undo.
5. Repeat an authorized movie or explicitly identified NFO/XML workflow.
6. Install preview.7 and repeat the reviewed plan in the GUI.

Evidence: live CLI output, provider attribution, before/after hashes,
directory inventory, GUI screenshot and undo record. Report in **#41**.

### [Issue #46: Uno Linux/macOS command walkthrough](https://github.com/swigerb/MediaMatch/issues/46)

1. Launch each Uno desktop head on Linux and macOS.
2. Open/close the console with pointer and keyboard.
3. Enter a parseable `scan` or `dry-run` command.
4. Attempt mutation or apply.
5. Confirm mutation is rejected or disabled truthfully.
6. Confirm no host mutation, shell process or terminal emulation occurs.

Evidence: OS/runtime version, pointer/keyboard recording, gate screenshot,
console output and unchanged inventory. Report in **#46**.

## Maintainer decisions and external gates

### [Issue #34: Roadmap decision](https://github.com/swigerb/MediaMatch/issues/34)

1. Review the batch-failure policy within the mNamer workflow adoption:
   continue-on-error versus atomic rollback.
2. Record the approved, rejected and deferred roadmap items, including R1-R6
   and independent clone versus hardlink fallback.
3. Record the maintainer's explicit position on provider-ID handling and
   review-versus-apply safety.
4. Do not authorize a fourth GUI provider-ID attempt without re-authorization
   in the maintainer decision.

Evidence: maintainer comment listing approved, rejected and deferred items,
the chosen continue-on-error or atomic rollback policy, and the explicit provider-ID
decision. Report in **#34**.

### [Issue #38: Partner Center identity and WACK](https://github.com/swigerb/MediaMatch/issues/38)

1. Inspect existing Store packaging and publisher configuration.
2. Reserve a distinct Media Match product identity under authorized maintainer
   control.
3. Replace manifest placeholders only with authorized inspectable identity.
4. Build a Store-compatible candidate.
5. Run WACK/certification in an approved environment.
6. Stop before submission or publication until concrete listing approval.

Evidence: reservation summary, distinct identity fields, package hash,
WACK report, manifest diff and listing/privacy/certification checklist.
Redact account data. Report in **#38**.

### [Issue #47: Final parity evidence index](https://github.com/swigerb/MediaMatch/issues/47)

1. Link evidence for #11, #20, #23, #25, #29, #35, #37, #39, #41, #43, #44,
   #45 and #46.
2. Include real companion argv and in-app tokenization vectors.
3. Include native Windows, Uno Linux/macOS, accessibility and clean-RID evidence.
4. Include maintainer decisions and independent code/UX signoff.
5. Record unresolved credentials/platform access as BLOCKED, not PASS.

Evidence: signed-off evidence index with exact revision, issue links,
remaining blocker and redacted artifacts. Report in **#47**.

### [Issue #42: Final epic gate](https://github.com/swigerb/MediaMatch/issues/42)

1. Verify that each child issue (#43, #44, #45, #46 and #47) is approved or
   explicitly closed.
2. Link the independent code and UX approval evidence for the integrated
   behavior.
3. Confirm the remaining credential and platform-access blockers are reported
   rather than passed.
4. Close #42 only after steps 1-3 are complete.

Evidence: all five child closure or approval links and the final
redacted native/external evidence index. Report in **#42**.

## Reporting template

Use this format in each issue comment:

```text
Status: PASS | FAIL | BLOCKED
Revision:
Installed candidate SHA-256:
Windows/macOS/Linux and version/build:
Steps performed:
Pass criteria result:
Evidence captured:
Secrets redacted: YES
Remaining blocker:
```

# Candidate V native retest delta

This document applies the existing
[Candidate U native retest runbook](candidate-u-native-retest-runbook.md) to
Candidate V on two disposable Windows 11 PCs. It does not replace the U runbook,
and it makes no hosted or native acceptance claim.

Candidate V is the re-cut 1.0.0 candidate at PR #215. The coordinator freezes
one source SHA and one tree for both architectures before testing.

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
Do not reduce this to a source-text or unit-test result.

For Match cancellation, verify final keyboard focus recovers to the affected
review row or its actionable review control after cancellation, never
`PART_BackButton` or `PART_PaneToggleButton`. User-moved-on focus must not be
stolen. Repeat in Light, Dark, and High Contrast, including 520x640 DIP layout.

For successful and failed History reverts, verify:

- success settles on `HistoryRevertResultToggle`;
- a failed revert retains a usable captured revert control or falls back to the
  remaining session row, History list, Revert action, or search box;
- stale success state is not used after a failure;
- title-bar `Back` and pane-toggle controls are never the final recovery target;
- Narrator speaks the complete `Revert error:` status, including the lock path,
  without interruption;
- `Page` or `Frame` as a settled target is FAIL;
- the active search filter remains intact;
- keyboard and pointer initiation retain the appropriate focus visual.

Native failure setup and exact fallback order come from PR #207. A missing
native Narrator or focus observation is `BLOCKED`, not PASS.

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
- recovery is limited to Edit filename, Choose another folder, and Skip;
- no overwrite action is reachable;
- unresolved conflict state blocks Apply;
- keyboard focus and AutomationIds make all three recovery choices operable;
- Cancel or Skip leaves the source and existing destination unchanged.

The dialog and its dead view model must remain absent. Native absence evidence
is recorded when the dialog cannot be opened and no dialog appears.

## PC-ARM64: Snapdragon Surface Laptop

The ARM64 PC must be native ARM64 Windows, not x64 emulation. Before installing,
uninstall any x64 MediaMatch desktop package. Do not launch or repackage by
substituting the x64 Setup.

### ARM-ID: architecture and package identity

Record the Setup filename and exact `<arm64 Setup SHA-256>` before installation.
Verify:

1. the installed product version is `1.0.0+<V>`;
2. `Get-Content "$env:LOCALAPPDATA\MediaMatch.Desktop\current\sq.version"`
   contains channel `win-arm64`;
3. Task Manager > Details > Architecture shows `ARM64` for the running
   MediaMatch process, not `x64`;
4. run:

   ```powershell
   & .\scripts\release\Assert-WindowsPeArchitecture.ps1 `
     -Directory "$env:LOCALAPPDATA\MediaMatch.Desktop\current" `
     -RuntimeIdentifier win-arm64
   ```

PASS requires the script to complete without incompatible PE findings and
the Task Manager process architecture to be `ARM64`. If either check is
impossible or contradictory, ARM-ID is BLOCKED or FAIL rather than PASS.

### ARM-SMOKE

Run these U runbook tests as an ARM64 subset. Required tests are marked first:

| Test | ARM64 requirement | Focus |
|---|---|---|
| T0 | Required | exact identity, Setup hash, product version |
| T1 | Required | clean first Home |
| T2 | Required | themes and layout |
| T4/F-07 | Required | Copy/Move/Test/undo and provider-call delta |
| T5 | Required | CLI help if run; in-app console no ARM-specific change |
| T6 | Optional | ambiguous picker smoke |
| T7 | Required | repeat Copy/no-op and undo |
| T9/T10 | Required | Match cancel and History revert focus |
| T11 | Required | settings persistence |
| T12/U-NAR | Required | live-region UIA and human Narrator evidence |
| T13 | Optional | rename/case behavior if not covered by T7 |
| T14 | Optional | local-index progress smoke |
| T16 | Optional | bounded console stream |
| U-B | Optional | console chord and 520x640 layout |
| U-68 | Optional | UIA cancellation repetition |
| U-FR | Required | separate onboarding and clean Home |
| U-39 | Optional | real Explorer folder drop; required only if a real physical drop is available |
| V-190 | Required | aliases, no-op, no clobber, negative control |
| V-191 | Required | native focus and Narrator recovery |
| T17 | Required | absent-profile and seeded-profile uninstall behavior |

U-UP does not apply because no ARM64 preview.9 package existed. U-UP evidence
must not be invented or substituted for ARM-ID or ARM-SMOKE.

ARM-SMOKE PASS requires the required rows to pass. Optional rows are BLOCKED or
NOT RUN if unavailable; they do not convert required failures into PASS.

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
  PC-ARM64/
    README.md
    observations.json
    identity/
      source.txt
      tree.txt
      arm64-setup-sha256.txt
    screenshots/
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

A screenshot or audit run alone is not a sign-off. `NOT RUN` and `BLOCKED` are
not success.

## Exact-build verdict and D-Q8 gate

D-Q8 requires an explicit exact-build Kobayashi verdict per architecture.
Microsoft Scout's two-PC run may provide observations, but only one of these
satisfies the independent sign-off gate:

1. a hosted UX-designer sign-off artifact whose `head_sha` and independent
   reviewer fields match the exact Candidate V architecture and build;
2. the maintainer-approved D-Q8 route with an explicit exact-build Kobayashi
   verdict.

Record `MISSING_SIGNOFF` as not signed off, never as success. A D-Q8 verdict
must name the architecture, source SHA, tree hash, Setup SHA-256, and report
date. Until each required verdict exists for the exact build, the release gate
is BLOCKED.

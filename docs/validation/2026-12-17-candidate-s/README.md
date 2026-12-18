# Media Match: Windows 11 native validation, Candidate S

**17 December 2026 | Human-watched Scout run | Not independent designer sign-off.**
This is a redacted test report, not a build or a release. The results apply only to
the installer below. They do not approve issue #138, console PR #142, or a
later `master` build.

The main file operations preserved the original files. **Repeat Copy still reported
two changes and left an active History session for files that no longer existed.**
The default profile path also appeared during uninstall. These observations warrant
separate investigation before another acceptance run.

| Identity | Value |
|---|---|
| Tested source | `1d674fc83ee331791ecc4bfc86f12456489bf206` |
| ProductVersion | `0.3.0-preview.9+1d674fc83ee331791ecc4bfc86f12456489bf206` |
| Installer | Windows x64, 117,017,883 bytes, `NotSigned` |
| Setup SHA-256 | `9974321C18DEB1DB7EF85BF0B0BE7E1752D43631DD8ED93F88D29874080A4C0F` |
| Environment | Windows 11, 150% scaling (144 DPI), default app window 2880 x 1537 physical pixels |
| Comparison only | S was rebuilt from the V5 source, but its installer is 77 bytes larger and has a different hash. The report base (`2b3c159e`) is not the tested source. |

## How to verify this report

Read [the machine-readable observations](observations.json) by step ID or download
the [redacted ZIP](evidence-redacted.zip). The ZIP contains only this report and
the same JSON. The [public manifest](manifest.sha256.txt) covers those two files
and the ZIP. Run `sha256sum -c manifest.sha256.txt` in this directory, or use
PowerShell from a checkout:

```powershell
foreach ($line in Get-Content -LiteralPath .\manifest.sha256.txt) {
    $sum, $file = $line -split '  ', 2
    if ($file -notin 'README.md', 'observations.json', 'evidence-redacted.zip' -or
        (Get-FileHash -Algorithm SHA256 -LiteralPath $file -ErrorAction Stop).Hash -ine $sum) {
        throw "Invalid entry or checksum: $file"
    }
}
$run = Get-Content -Raw -LiteralPath .\observations.json | ConvertFrom-Json
$run.steps.PSObject.Properties.Value | Group-Object result | Select-Object Name, Count
$run.steps.T7, $run.steps.T10, $run.steps.T12, $run.steps.T17 | ConvertTo-Json -Depth 8
```

The private archive contained 478 hashed files and its manifest. All 479 entries
were checked before extracting the measurements. Public checksums verify the
published bytes, **not** a reproduction of the Windows session. Screenshots,
personal identifiers, user paths, raw logs, UI trees, credentials, journal
identifiers, private evidence hashes and application binaries are excluded.

## Results

**All 23 steps:** 12 PASS, 6 FAIL, 5 BLOCKED, 0 NOT RUN.
**T0 through T17 alone:** 7 PASS, 6 FAIL, 5 BLOCKED, 0 NOT RUN.
These are the recorded results against the test instructions. Later source checks
below explain where those instructions differ from the implementation. Subchecks
do not count as additional tests.

| Step | Result | Observation |
|---|---|---|
| 2.1 | PASS | Physical display and per-window DPI readings superseded an initially virtualized reading. |
| 2.2 | PASS | No installation or default profile existed at preflight. |
| 2.3 | PASS | 507 synthetic fixtures, including 500 empty batch files; output empty. |
| 2.4 | PASS | Both disposable profile overrides verified in the non-elevated Setup shell. |
| 2.5 | PASS | Setup size, signature state and checksum matched the approved S rebuild. |
| T0 | FAIL | Branded install and auto-launch worked. Settings appeared first; diagnostics included the commit. See F-04 and F-05. |
| T1 | PASS | On empty Home, Add files and Add folder were named. Match and Apply were disabled with workflow guidance. |
| T2 | PASS | Three empty and nine loaded theme/size views. The full console heading, List tab and nonzero review/drop surfaces were present. |
| T3 | BLOCKED | All seven actions toggled once and all three opens focused the input. App-only latency was not measured. |
| T4 | BLOCKED | Reviewed TVmaze Copy, Move, both Test Plans and both undos passed file checks. Provider calls during Apply could not be counted. |
| T5 | FAIL | Both bare help forms failed. Flag help, scan, match, dry-run, history, clipboard, clear and reopen worked. |
| T6 | PASS | Five distinguishable choices. Escape, mouse and UI Automation (UIA) each cancelled with exit 130, a responsive app and no file changes. |
| T7 | FAIL | Initial movie and episode copies succeeded. Repeat reported two changes. Unknown token and unbalanced brace produced actionable errors. |
| T8 | PASS | No synthetic marker in viewer rows, exported text, logs or settings. Discard removed the unsaved value. Stubbed 429/503 cases NOT RUN. |
| T9 | PASS | All 36 requested manual dialog and panel cells captured. Automatic recovery had a separate focus problem, F-09. |
| T10 | FAIL | Both original reverts and export worked. The active repeat session referenced absent destinations. |
| T11 | PASS | Light persisted. Locked save preserved the file. Invalid JSON did not crash startup. Restored settings matched the backup. |
| T12 | FAIL | Two identical load events; none on clear. Visible count and sampled row names were correct. |
| T13 | BLOCKED | The driver could not verify both Explorer drop endpoints. No drag was sent. No product verdict. |
| T14 | BLOCKED | Names, roles, keyboard walk and console live region captured. No verbatim Narrator observations. |
| T15 | BLOCKED | No credentialed OMDb lookup. Unconfigured menu hints and the Episodes list were checked separately. |
| T16 | PASS | Streamed progress during a 10,500-file scan. Exit 0, 1,000 retained, 9,506 discarded. Copy and Clear worked. |
| T17 | FAIL | Uninstalled, removed both overrides and restored display state. The previously absent default profile path remained present. |

## Findings and retest criteria

### F-01: Default profile path during uninstall

**Major, T17.** One uninstall. The default profile path was absent at preflight
and after the app closed. It was present during the uninstall progress dialog
and on the final checks. Only existence was tested. Neither the writer nor the
contents are known. This is a different phase from the guest log in issue #138.

On a disposable Windows image, verify both overrides, close the app and use
Installed apps to remove it. Compare existence before, during and after removal.
Repeat with a pre-seeded disposable default profile. An absent profile must stay
absent; an existing one must remain untouched. Preserve the isolated settings
and remove the installation. Do not inspect or delete a real user profile.

### F-02: Repeat Copy and History

**Major, T7 and T10.** One repeat batch, two items. With one explicit output root,
copy a movie and episode in separate sessions, then match the outputs again.
The tested patterns were `Movies/{n} ({y})/{n} ({y}){extension}` and
`Series/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}`. The providers were
Wikidata Q83495 and TVmaze 169. The UI selected both unchanged paths and reported
two applied. Paths, hashes, sizes and write times did not change. Reverting the
original copies reduced output files from 2 to 1 to 0. The remaining export
contained two active same-path records. No one reverted that session.

Track under #29 and #74. A repeat should explain
that the items are already organized, count no work and create no undo session.
A mixed batch should count and journal only actual changes. Preserve original
Copy undo, legitimate case-only Move, companion files and no-overwrite behavior.
The existing service test (`Issue29TemplateSafetyTests.cs:79-135`)
uses a default movie **Move**, not the observed WinUI **Copy** flow. Trace the
production path before assigning a cause.

### F-03: Home announcements

**Major, T12.** One completed load/clear pair, Light. Add the 500-file folder,
then select all sources and remove the selection. The app-scoped UIA listener
recorded two `StatusMessageText` live-region events about 16 ms apart for the
load, and none for clear. The UI went from 500 to 0. No speech was inferred.
Supplemental picker attempts stopped before submission.

Use #167 D-27. Confirm with
a second listener before changing behavior. Expect exactly one operation-level
announcement per load and clear, including repeated cycles, with no per-file
burst and no disagreement with the visible status or row names.

### F-04: First-run destination

**Minor, T0.** One clean launch, Dark. The instructions expected Home but
Settings showed "Ready to rename" and "Go to Rename". This matches the
tested startup branch (`src/MediaMatch.App/App.xaml.cs:78-91`) and #78.
For #35, test first-run onboarding
and Home as separate states: one accessible action to Rename, visible Add routes
and a reason for disabled Apply. Do not treat onboarding alone as a regression.

### F-05: Diagnostics version

**Minor, T0.** One verified export. Footer and About showed `v0.3.0-preview.9`.
Diagnostics used the full ProductVersion, not the expected FileVersion `0.3.0.9`.
That is correct for S's release notes (`docs/releases/windows-0.3.0-preview.9.md:68-74`)
and its version test (`LogViewerEntriesTests.cs:14-22`). On `master` at `2b3c159e`,
lines 74-81 of the release notes differ. Compare each build with its own contract, including the exact commit
where required. The first export's location was unconfirmed; only the verified
export supports this comparison.

### F-06: Console reaction time

**Observation, T3.** Dark. Ctrl+Shift+C from the input, toggle and Home navigation
closed once each. UIA reopens focused the input. The mouse closed once. The
299-547 ms measurements include driver launch and sampling. No app slowdown was
established. Under #61 and PR #142, time delivery to rendered
transition separately, check the approximate 300 ms goal, modal suppression and
held keys. S includes the PR but is not its isolated head.

### F-07: Provider calls during Apply

**Observation, T4.** Dark. Even the known lookup produced no explicit provider
marker. Neither Apply window can prove the absence of another lookup. In
#47 and #41, use a positive-control
provider counter that detects Match, then require zero additional lookups for
each reviewed Copy and Move. Keep exact destination and hash checks. Do not
infer rematching or reopen #11 from missing telemetry.

### F-08: Help syntax

**Minor, T5.** Dark. `help` and `help rename` each returned usage error 2;
`--help` and `rename --help` each succeeded. The shared command tree
(`MediaMatchCommandLine.cs:236-245`)
directs callers to `--help`. Agree on bare aliases or actionable flag guidance.
Verify both hosts use the same policy and never execute the requested command
on a help path. The separate usage-name issue belongs to #56 and #60.

### F-09: Focus after automatic match recovery

**Minor, T9.** In one Dark run, Escape from `MatchRecoveryDialog` opened by
Match returned focus to `PART_BackButton`. Escape after manual Choose match
returned to `ChooseMatchButton` in all three themes. Compare the two paths on
an ambiguous synthetic episode. Expect visible keyboard focus on the enabled
invoker or a stable control in the affected review row after work settles. Do
not approve the ambiguous row on cancel. The separate History fallback after
both reverts is already tracked in #167 D-36. The #68 console cancellation
stall did not recur in the three T6 checks.

### F-10: Unconfigured OMDb visibility

**Observation, T15.** Light. Both Home submenus offered "Configure key in
Settings"; Episodes showed only TVmaze. Issue #113
explicitly specifies configuration hints in Home. Test the configured Episodes
list and candidate rows separately under #138 E,
with maintainer-only credential entry and capture paused. Removing the key
should remove the configured Episodes option. No real key was provided or used.

## Other limits

- The fixtures were synthetic. Both T4 Test Plans changed nothing. Each Apply
  affected the two selected rows only. Both undos restored the original 507
  paths and hashes. The 10,500 later scan fixtures were counted separately.
- T2 covered Dark, Light and Aquatic at default, minimum (520 x 640 DIP) and
  maximized sizes. Minimum review and drop heights were 70 and 72 pixels in
  all themes. T9 covered seven dialogs and five panels per theme. Keyboard End
  and Home reached 100% and 0% in Episodes. No paired V4/V5 contrast result,
  scroll-resume proof or independent visual verdict is implied.
- Hostile-title and multi-disc metadata cases were blocked. The MediaInfo
  random-byte error was not a populated inspector test. Clear was disabled for
  an unsaved synthetic key as specified by #112.
  A blank viewer capture was excluded in favor of a later zero-result check.
- Issue #39 still needs real Explorer
  drops onto empty and populated Home, including duplicates, mixed input,
  unsupported and empty folders. Issue #44
  still needs human listening evidence. Use a fresh build identity for any rerun.

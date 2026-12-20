# Candidate V and UX review | 19 December 2026

**Hold #215 for exact-head review.** The [owner decisions](../../MAINTAINER-DECISIONS.md) govern the corrected #215 and subsequent merges. No historical result here transfers to a new head. Kobayashi reviewed the submitted evidence independently. The [original review](review.json) contains the findings and ten decisions. Its paths identify local evidence at review time, not public download links. The individual files below reproduce each decision. Neither a local decision nor a passing build grants protected-environment approval.

**20 December update:** All seven post-V components cleared independent review for integration into [#245](https://github.com/swigerb/MediaMatch/pull/245), not for merge. See the [final decisions and exact-head reconciliation](#final-integration-decision).

## Corrective engineering reviews | 20 December

These are code reviews and direct-launch observations, **not** protected designer verdicts. Neither rejected revision is an installation target. The [seven witnessed rows](../../scout/SCOUT-ACTION-REQUIRED.md) cannot inherit any of these results.

- **Keaton, cycle 1: `NOT_SIGNED_OFF`**, `8fd0de44601d090f9eb4af54e329538535abdf6f`, tree `3285ff2c721a44a3c4e6a5c80a26be16ebdea57e`. Ctrl+M lost the first source checkbox, Clear could overlap Revert, and a pending revert stole focus after a deliberate move through the footer to Export. The private package was rejected.
- **Keaton, cycle 2: `NOT_SIGNED_OFF`**, `65f273bf90d075da9904cac7df0b813d79a02f27`, tree `9054da3b1c0805fe0228e746a77c48e4a43f2212`. Independent revisions resolved all three previous findings. New finding: Ctrl+M from a discovered subtitle's review checkbox lost its origin when the preview recreated the row. The native reproduction landed on the first **video** row even though the subtitle checkbox was available. No writes.
- **Keaton, cycle 3, independent code review:** “No significant issues found in the reviewed changes.” Scope: [all 14 corrective commits](https://github.com/swigerb/MediaMatch/compare/e16a32e1d5d52328f640acc8d24efd7580640afd...1d128272665105de71c80bf641da5742c7db9a48), including the independently produced companion fix. This is not Kobayashi approval.

### Corrected x64 candidate

[#215](https://github.com/swigerb/MediaMatch/pull/215) `1d128272665105de71c80bf641da5742c7db9a48`, tree `3e1ad91f9a96a57702c65f4b4cac0041fec1739c`. Private unsigned Velopack `MediaMatch.Desktop`, `win-x64`, EXE and DLL `1.0.0+1d128272665105de71c80bf641da5742c7db9a48`. **Not installed, not a master build.** [Seven witnessed checks](../../scout/SCOUT-ACTION-REQUIRED.md): 0/7. The [protected gate](https://github.com/swigerb/MediaMatch/actions/runs/50660892274/job/156323228965) returned `BLOCKED / MISSING_SIGNOFF`. Six Windows Server captures cannot replace the authorized Windows 11 review.

| Private file | Bytes | SHA-256 |
|---|---:|---|
| `MediaMatch.Desktop-win-x64-Setup.exe` | 117,038,110 | `F3A7F55F0BFC766DA17D6FD879FD438D3B99069F3E8BD1F717BC797D24257E75` |
| `MediaMatch.Desktop-1.0.0-win-x64-full.nupkg` | 109,421,086 | `C04C51B844C45AA989509ED029C34308BE3C22CC321EFFC6AEC41CAA3E16A01E` |

Release solution and x64 WinUI: zero warnings or errors. Nine suites including live providers: **3,160 passed** (1,048 desktop), zero failed, five skipped (ReFS, 8.3, three Unix). Pester: **105 passed**. Trusted static scan: 40 XAML files, no findings. [CI](https://github.com/swigerb/MediaMatch/actions/runs/50660892311) and [all 13 cross-platform jobs](https://github.com/swigerb/MediaMatch/actions/runs/50660892251) passed. The PR Linux artifact identifies the synthetic merge `62b992ba` (same tree); the [separate branch build](https://github.com/swigerb/MediaMatch/actions/runs/50662228356) produced Linux `0.2.0+1d128272665105de71c80bf641da5742c7db9a48`. [Uno Settings at 720 × 640](../20261220/v1-uno-linux.png): isolated offline X11, Tab reached the second field. No macOS visual claim.

**Windows 11 x64, 144 DPI, isolated settings and logs.** For extracted runs all 649 payload files matched the package manifest. Six release checksums and 139 upstream licenses verified. The separate same-source self-contained build has different DLL bytes. Only rows explicitly labeled “extracted” tested the package payload. None ran Setup.

| Source and scenario | What was observed |
|---|---|
| Self-contained: [Cancel](../20261220/v1-cancel.png) | Light and Dark, default and 520 × 640 DIP: four automatic and six manual cancellations. Ten settled on the second row's Choose match, Tab reached its provider action, Apply remained disabled, no media or journal writes. |
| Self-contained: [Conflict actions](../20261220/v1-actions.png) | Both sizes and themes: keyboard focus reached Edit filename, Choose folder and Skip. Minimum widths 149, 158 and 68 physical pixels respectively, all 48 high. Collision blocked Apply; Skip preserved both hashes and left no journal. |
| Extracted: cancellation in [Light](../20261220/v1-payload-cancel-light.txt) and [Dark](../20261220/v1-payload-cancel-dark.txt) | Repeated on the package: four two-dialog automatic cancellations and six manual cancellations. At default and minimum, all ten settled on the second file's 48 × 48 Choose match, then Tab reached its provider action. Both rows still needed review, Apply stayed disabled and both files were unchanged with no journal. Minimum focus rings: [Light](../20261220/v1-payload-cancel-light.png), [Dark](../20261220/v1-payload-cancel-dark.png). |
| Extracted: collision in [Light](../20261220/v1-payload-conflict-light.txt) and [Dark](../20261220/v1-payload-conflict-dark.txt) | A destination appeared after Match. Apply was blocked. At default, maximized and minimum, Edit filename → Choose folder → Skip stayed visible and enabled. At minimum, Enter on Skip kept both hashes and left no journal. Action crops: [Light](../20261220/v1-payload-actions-light.png), [Dark](../20261220/v1-payload-actions-dark.png). |
| Extracted: [regenerated subtitle checkbox](../20261220/v1-companion.png) | Ctrl+M restored the enabled 48 × 48 review checkbox after a changed-selection rematch (2 → 0 → 2). Two automatic Escapes from the first source checkbox restored that checkbox. No media or journal writes. Local path redacted. |
| Extracted: [Undo](../20261220/v1-undo.png) | Two Move trials and one Copy. Each had 0 → 3 → 3 → 3 TVmaze attempts before Match, after Match, immediately after Apply and settled. Undo Batch twice and Ctrl+Z once restored the verified original bytes, removed the reviewed Pilot destination, marked the journal entry undone and focused Match. |
| Extracted: [repeat Copy and History](../20261220/v1-repeat-copy.txt) | Replayed [Candidate S F-02](https://github.com/swigerb/MediaMatch/blob/1d128272665105de71c80bf641da5742c7db9a48/docs/validation/2026-12-17-candidate-s/README.md#L98-L115) with both templates and one initially absent library root. Wikidata Q83495 and TVmaze 169: both Test Plans were read-only. Each explicit Copy created one verified output and one session. Reopening the two outputs together with Auto showed both provider IDs, two in-place rows and **Already organized. Nothing to apply.** Apply and Test Plan were disabled. Both shortcuts preserved all four hashes, timestamps and the journal. The original History reverts reduced outputs and active sessions 2 → 1 → 0. Both original hashes survived. |
| Extracted: [History replay](https://github.com/swigerb/MediaMatch/blob/1d128272665105de71c80bf641da5742c7db9a48/scripts/validation/Test-HistoryRevertFocus.ps1) | Revert success focused the summary. During journal lock Clear was disabled. Timeout preserved the filter, removed stale success and left the file untouched. Direct and footer-to-Export moves retained deliberate focus. |
| Extracted: [two UIA listeners](../20261220/v1-announcements.csv) | Each listener recorded one polite 20024 for each of eight [successful reverts](../20261220/v1-history.png) (first and repeat in each size and theme) and two [held-lock failures](../20261220/v1-busy.png). Space opened details, Enter closed them. Revert → Export → Clear → Search → session stayed four Tabs. Both listeners also recorded one load and one clear per 500-file cycle, twice in Light. The other four rows are session counts. No speech inference. |
| Extracted: [console cancellation record](../20261220/v1-cycles.csv) | One PID, five distinct TVmaze choices, ten consecutive UIA InvokePattern cancellations. Waited 30.41–30.67 seconds per cycle. Ten responsive exits 130, dialog gone, no source or journal writes. |
| Extracted: [episode results focus](../20261220/v1-episodes.png) | [Light](../20261220/v1-episodes-light.txt) and [Dark](../20261220/v1-episodes-dark.txt), default and minimum: selecting series 169 put focus in the results pane. End reached 100%, Home reached 0%. Refresh at 50% retained S03E01 at default and S03E08 at minimum. Page Down moved to 89.60% and 58.74% respectively, still focused. The image is a crop of the minimum pane after Page Down. |
| Extracted: [Match guidance](../20261220/v1-guidance.txt) | Checked empty, implicit all, explicit selection, explicit none, reviewed unchecked and reviewed selected. Each of the four enabled states showed a tooltip matching UIA HelpText. The two disabled states exposed their instructions through HelpText; no hover claim for disabled controls. |
| Extracted: console keys in [Light](../20261220/v1-console-light.txt) and [Dark](../20261220/v1-console-dark.txt) | At default and minimum, Ctrl+Shift+C from the source checkbox reached the input and returned to that checkbox. The draft survived reopening. Closing from Input, Copy or Clear returned focus to the console toggle. F1 kept focus in the shortcut dialog and suppressed the chord. No media or journal writes. |
| Extracted: Settings | Light → Dark autosaved. Extra Large (18px) exposed Save, and both choices survived restart. With the settings file locked before launch, Retry appeared and Save remained hidden even after a font change. Malformed JSON also showed Retry. Both launches stayed responsive and preserved the input bytes. The isolated fixture was restored. |

### Console and CLI replays | 20 December

**Current master, not a transferred candidate result.** For [#68](https://github.com/swigerb/MediaMatch/issues/68), [the presentation fix](https://github.com/swigerb/MediaMatch/commit/9b2a56698473edaaf752c43ec19582ac2383e5fa) is an ancestor of [the tested source](https://github.com/swigerb/MediaMatch/commit/2b3c159e64892c67b15b752f0a1d9898f57a71cf). Windows 11 x64, Light, isolated self-contained `0.3.0-preview.9+2b3c159e64892c67b15b752f0a1d9898f57a71cf`, not the original preview installer. The synthetic `The.Office.S01E01.1080p.mp4` exercised `match "<file>" --episode-api tvmaze`.

- [Ten consecutive window-targeted InvokePattern calls](../20261220/master-68-cycles.csv) on `CloseButton` in one process and window: the same five numbered choices on every trial, including two Pilot entries distinguished by TVmaze IDs 526 and 57168. Observed exit 130 in 0.46–0.52 seconds. After 31.39–31.59 seconds each time, the dialog was gone and the app remained responsive. Normal window close exited 0.
- [Separate input trials](../20261220/master-68-inputs.txt) used Escape from the fourth choice, Enter on Cancel and a synthesized pointer click on Cancel (not InvokePattern). All 13 attempts reported cancellation, preserved the one source file and created no undo journal. The second process also closed normally. This tests the reported stall, not installation or speech.

**Corrected #215** (`1d128272`), not master:

- [Six standalone archives](https://github.com/swigerb/MediaMatch/issues/45#issuecomment-7893014152), [two x64 runtime replays](https://github.com/swigerb/MediaMatch/issues/45#issuecomment-7893158412) and [live TV and movie results](https://github.com/swigerb/MediaMatch/issues/41#issuecomment-7893171325). With .NET Core runtime 11.0.1 and no SDK in either runtime root, Windows selected Wikidata Q83495; network-isolated Linux attempted remote lookup, then selected local NFO. Both moved and restored the synthetic movie and sidecar. Windows also moved and restored the reviewed TVmaze 169 Pilot file.
- Windows terminal and extracted WinUI console: `help` matched `--help`, and `help rename` matched `rename --help` within each host (exit 0). `help nosuch` returned usage guidance and exit 2. No media or journal change. The installed console is still unverified.
- Linux Uno, isolated offline X11 at 1024 × 640: [opened by pointer](../20261220/v1-linux-click.png), [submitted a one-file scan with Enter](../20261220/v1-linux-scan.png), then [closed with Ctrl+Shift+C](../20261220/v1-linux-toggle.png). Six entries, exit 0, unchanged input SHA-256, no journal. This covers detection and presentation, not live matching, native Apply, macOS or a protected verdict.

### Combined UX engineering before the V merge

These are isolated self-contained x64 comparisons for #245, **not** sign-off on the final combined tree. The [original integration decision](#final-integration-decision) remains limited to `be8239a5`.

- At 520 × 640 DIP and 144 DPI the second selected Filter file was [offscreen at 0 × 0](../20261220/ux-filter-before.png) on `a11be135ed6cfb92e0a05d1f2a51fa0875ae255e`. With the measured toolbar and bounded rows on `83b798e833f55e63e2e681a5735954537e359ca7`, it [remained visible at 670 × 67](../20261220/ux-filter-after.png). Both rows were visible in Light and Dark at default, maximized and minimum sizes.
- On `83b798e8`, Send landed on [Toggle command console](../20261220/ux-send-before.png). On `808cea71e736404b32cf8735e589e6dce7628143` minimum Dark, Enter on Send focused [the filtered second file](../20261220/ux-send-filter.png) and [the newly added List file](../20261220/ux-send-list.png). Tab reached each file's inclusion checkbox. No source or journal writes.

### Combined UX review after integrating corrected V

**Keaton, cycle 1: rejected.** Local rehearsal `6be4cc06c93a17e546de0918db04b20dcb2e419e` (tree `99ade3a8cf7263933b5c9c445e1c32605d63a537`) joined `808cea71` and corrected `1d128272`. Nine test suites passed 3,430 cases (five platform skips); Pester passed 136. Independent review still found four defects: overlapping episode previews could publish duplicate rows, completion could steal deliberate focus, Ctrl+M could leave a conflicted row, and long History results had no scrollable details. In a native replay with an existing Pilot destination, Ctrl+M moved from `PairedInclusionCheckBox` to toolbar `MatchPreviewButton` even though all five row actions were enabled and onscreen. Both files remained intact. This is not an installation or sign-off target.

**Independent corrections, engineering replay only.** Windows 11 x64, 144 DPI, isolated self-contained `1.0.0+7df2b36ceb8514183d2fe95d1900b5a31ea4e461`, tree `1bfb03c51f65182f6e0a1fc440e0c76a8b186c7f`. Release solution and x64 WinUI builds: zero warnings or errors. Nine suites: 3,441 passed (1,254 desktop), zero failed, five platform skips. Pester: 136 passed. This is an intermediate revision, not protected sign-off.

| Scenario | Observed result |
|---|---|
| Episodes, delayed Send | [Console input](../20261220/ux-episode-console.txt) kept focus through the transition from 0 to 105 matched, with 105/105 staged. In a [separate 200-file run](../20261220/ux-episode-overlap.txt), navigating back and sending again produced a [busy warning](../20261220/ux-episode-overlap.png). Focus stayed in Episodes search. Returning to Rename showed 200/200 selected; the 12 visible proposals were distinct and included Pilot and 1080p. Neither run changed the sources or created a journal. |
| Conflict recovery | Ctrl+M from the inclusion checkbox landed on Edit filename. [Light](../20261220/ux-conflict-light.txt) and [Dark](../20261220/ux-conflict-dark.txt), default, maximized and minimum: Tab reached Edit, Choose folder, Auto-number, Replace and Skip in order. Minimum [Edit](../20261220/ux-conflict-light.png) and [Skip](../20261220/ux-conflict-dark.png) focus rings. Ctrl+Enter did not apply the unresolved conflict. Skip preserved both files. Replace was not invoked. |
| Partial History revert at minimum | [Before](../20261220/ux-history-overflow.png), the result hid Search and Sessions. [After](../20261220/ux-history-summary.png), 31 of 33 files were restored. Both occupied originals, their two destinations and an unrelated session stayed intact. [Keyboard traversal](../20261220/ux-history-keys.txt) reached the details. The first End stopped at entries 5/4; a second reached the [last failure](../20261220/ux-history-last.png). Home returned to the first entries and Tab exited. [Listener 1](../20261220/ux-history-observer1.txt) and [listener 2](../20261220/ux-history-observer2.txt) each received one UIA notification, not evidence of audible speech. |
| Rename layout: failed | At [520 × 640 DIP](../20261220/ux-paired-before.png), the paired cards stayed side by side and hid suffixes. At the [measured 2,414 × 703 physical pixel viewport](../20261220/ux-density-before.txt), only seven complete rows fit; the eighth was clipped to 63 pixels. The warning on episode 2 remained unchecked. Do not count this as a pass for #219 or #73. |

### Evidence for the second review only

Windows x64, 144 DPI, isolated settings and logs, self-contained EXE and DLL `1.0.0+65f273bf90d075da9904cac7df0b813d79a02f27`. Release solution and WinUI builds: zero warnings or errors. Nine suites: 3,154 passed (1,042 desktop), zero failed, five skipped (ReFS, 8.3 and three Unix cases). Pester: 105 passed. Static audit: 40 XAML files, no findings.

| Scenario | What was observed |
|---|---|
| [History success and lock failure](../20261220/v65-history-result.png) | Two identical successes per size and theme. Space and Enter exposed details. Keyboard focus was visible on the result, then on Revert after timeout. The filter persisted, the stale result disappeared, and Clear was disabled during the wait. Export retained deliberate focus by both routes. Four Tabs reached Sessions before and after: Export, Clear, Search, session row. |
| [Two UIA observers](../20261220/v65-announcements.csv) | Both listeners recorded one polite 20024 per success, including the first, and one safe error per timeout. Two 500-file load/remove cycles each raised one load and one clear event. The CSV pairs observations, not separate announcements. This is not speech evidence. |
| [Conflict, cancellation and Undo focus](../20261220/v65-actions.png) | Light/Dark, default and 520 × 640 DIP: Edit, Choose folder and Skip were reachable. Apply was blocked; Skip preserved both files. Four automatic and six manual Escape cases returned to the second row, Tab reached the provider action, and no approval or journal write occurred. Ctrl+M and two Escapes restored the first **source** checkbox. |
| Apply and recovery | One Copy and two Move sessions each recorded three successful TVmaze GET attempts during Match and zero more at Apply or settle. Undo Batch or Ctrl+Z restored the exact bytes, removed the reviewed output and focused Match. |
| [Console cancellations](../20261220/v65-cycles.csv) | One responsive PID, five distinct choices per cycle, ten UIA cancels with a 30-second minimum dwell each, ten exits 130. No source or journal writes. |
| Console retention and shortcuts | The 10,500-file scan exited 0, retained 1,000 entries, discarded 9,507 and cleared to zero. A separate in-memory clipboard replay verified all 1,000 copied lines in order. Draft retention, modal suppression and console overflow worked at minimum. No system clipboard, uninterrupted scroll-resume or physical held-key claim. |

## Candidate V

Source `e16a32e1d5d52328f640acc8d24efd7580640afd`, tree `ab5603c06c5402067f7c2ff94f9d122e6406b81e`. ProductVersion `1.0.0+e16a32e1d5d52328f640acc8d24efd7580640afd`. No candidate changes.

- [x64: NOT_SIGNED_OFF](KOB-V-X64-20261219.json). Windows 11, 144 DPI, isolated direct execution from the verified full NUPKG (`D7072DAD6CF574ED997B6727EC0DE44C31320B3C198C471E025D1AA43CD8728C`). Not an installation. [Desktop: 976](https://github.com/swigerb/MediaMatch/pull/215); [terminal: 258](https://github.com/swigerb/MediaMatch/issues/47#issuecomment-7880325758). No acceptance credit for the separate registered development launch.
- [ARM64: BLOCKED for independent design evidence](KOB-V-ARM64-20261219.json). The [maintainer's manual PASS](https://github.com/swigerb/MediaMatch/blob/5e57b7ad6e9d5f57362811bb39fe750a8092d191/docs/validation/arm64-maintainer-20261219.md) stands. It does not identify individual cases or bind an installer hash. **No repeat or reset.**

| x64 scenario | Observed result |
|---|---|
| [Console match cancellation](https://github.com/swigerb/MediaMatch/issues/68#issuecomment-7880522739) | [10/10](v-cancel.csv) consecutive cancels, exit 130, responsive, no writes to source or journal. Elapsed seconds include the deliberate wait. |
| [Automatic vs manual Escape](https://github.com/swigerb/MediaMatch/issues/181#issuecomment-7880549193) | Light default and minimum: Add files after automatic cancellation, not Match or the row. Manual returned to Choose match. |
| [Undo and History](https://github.com/swigerb/MediaMatch/issues/181#issuecomment-7880496614) | Undo restored bytes but landed on Toggle Navigation. History success landed on Export. Filtered lock timeout retained old success; failure focus inconclusive. [Two crops from one failed frame](v-history.png), private path excluded. |
| [Minimum conflict](https://github.com/swigerb/MediaMatch/issues/61#issuecomment-7880548811) | [Choose folder clipped; Skip missing](v-conflict.png), focused Skip offscreen at 0 x 0. Both files preserved. Removal of the unused #195 dialog does not fix this. |
| [Episodes scroll](https://github.com/swigerb/MediaMatch/issues/167#issuecomment-7880599184) | Light/Dark at default/minimum: End 100%, Home 0%, 50% resumed in 4/4 cases. Reselection did not retain pane focus. This does not prove four-stage tooltip, overlay or speech acceptance. |
| [Index progress mutants](https://github.com/swigerb/MediaMatch/issues/131#issuecomment-7880641915) | Separate instrumented V source export, not release bytes. UIA 20024 hit progress at 10/20/100 only, C1 never fired, C2 hit status instead. Numeric range and label tracked 1/9/10/17/20/100 in all three. No dataset, terms acceptance or speech claim. |
| [Match guidance](https://github.com/swigerb/MediaMatch/issues/167#issuecomment-7880842504) | Exact HelpText at all four stages, including implicit all, explicit one and explicit none. Hover was refused; these are not tooltip pixels. |
| [Dark before / during / after](v-dark.png) | Additional isolated five-choice console dialog, then Cancel (130). At fixed content and pane points the grayscale values went 39/32 to 28/22 to 39/32. This proves dimming and restoration on this build, not installed High Contrast. The console and window identifiers are cropped out. |

## Post-V UX: first review, not transferable to new revisions

Exact baseline `eca7444762b71564848d50b37dd8729b8b9ca23e` incorporates #231, #236, #237, #239, #243 and #244. [First-run Settings crashed](https://github.com/swigerb/MediaMatch/issues/224#issuecomment-7880266157); there is no successful matched Settings frame for that path. `ae45f3ee5f3568aead26360acb44f39db76300dd` is a **diagnostic comparator** after the Settings and [file import](https://github.com/swigerb/MediaMatch/issues/219#issuecomment-7880496819) repairs, not the original baseline.

All eight self-contained x64 heads were **NOT_SIGNED_OFF**. The [overlapping switch](toggle-before.png) was inherited from the comparator. #234 and #245 also [clipped the episode count](footer-before.png) at 520 x 640 DIP. The named results scroller and episode checkboxes are separate, necessary keyboard stops. Down/PageDown scrolled; Tab reached the checkboxes; Space selected Pilot; Enter staged it without a file write. Landing focus still needed work.

| Decision | Desktop passed | Cross-platform run |
|---|---:|---|
| [#232](KOB-PR232-X64-20261219.json) | 1,030 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50580541602) |
| [#233](KOB-PR233-X64-20261219.json) | 1,043 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50580544134) |
| [#234](KOB-PR234-X64-20261219.json) | 1,056 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50580546221) |
| [#238](KOB-PR238-X64-20261219.json) | 1,034 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50580548535) |
| [#240](KOB-PR240-X64-20261219.json) | 1,050 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50580550433) |
| [#241](KOB-PR241-X64-20261219.json) | 1,040 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50580552388) |
| [#242](KOB-PR242-X64-20261219.json) | 1,039 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50580554203) |
| [#245](KOB-PR245-X64-20261219.json) | 1,156 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50581020181) |

Combined `80839189feeb9f17685b96f363da9e800466ebf0`: [3,340 passed including desktop, eight skipped, 136 additional Pester passes](https://github.com/swigerb/MediaMatch/issues/47#issuecomment-7880599378). #235 is excluded. Do not treat these counts as additional unique tests on top of the component runs.

## Revised builds | 20 December

[Kobayashi's second review](cycle-2/review.json) cleared [#232](cycle-2/PR232.json), [#233](cycle-2/PR233.json), [#234](cycle-2/PR234.json) and [#241](cycle-2/PR241.json) for integration **only**. The reviewer rejected [#238](cycle-2/PR238.json) for clipped History content, [#240](cycle-2/PR240.json) for the inaccessible end of the preset editor, [#242](cycle-2/PR242.json) for clipped actions and [the local rehearsal](cycle-2/PR245.json) for all three. These decisions apply to the revisions below. No merge approvals.

The [early build receipt](baseline-builds.csv) records original heads, not the current PRs. At `eca74447`, the comparison covered #231 Rename, #236 Console and #239 About. The #237 Settings crash and #243 Settings readiness timeout blocked the original path. #244 had no GUI change (CLI: 162 passed, two skipped). Do not infer that all six passed visual review. The revised self-contained builds below ran with isolated settings/logs, synthetic media and per-process UI Automation. [48 measurements](settings-uia.csv) show the revised [TV label and switch](toggle-after.png) visible with an 18-19 physical pixel gap at default, minimum and maximized sizes in Light and Dark. The last six rows are a local rehearsal, **not** the published #245 head.

[Integrated comparisons](integrated.png): each row shows the corresponding pre-merge parent on the left and `eca74447` on the right. From top to bottom: #231 moved Add files to the start of the command bar, #236 added the Console expand action and #239 grouped attribution under an expander. Other changes also landed between these snapshots.

Original `eca74447` reference crops: [History sessions](baseline-history.png), [Episodes](baseline-episodes.png) and [empty Rename](baseline-rename.png). These are default-size Dark reference states, not matched minimum-size failures. The original import crash prevents a like-for-like collision comparison. The clipped-action and clipped-footer crops below are from pre-correction UX builds, not the baseline.

| Revised target | Desktop passed | Hosted build | Evidence and limits |
|---|---:|---|---|
| #232 `c60e4cee` | 1,031 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50582503047) | [Filter: baseline above, revised below](filter.png). List and Inspector opened. Synthetic media produced an Inspector error, not a successful metadata read. F1 was blocked. |
| #233 `ce888cf3` | 1,045 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50582505529) | [Navigation: baseline Dark left, revised Light right](shell.png). History, Subtitles, Checksums and return to Rename succeeded after the height guard. |
| #234 `8213349d` | 1,059 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50582507896) | [Zero, one and two selected](footer-after.png) at 520 x 640 DIP. UIA toggled Pilot and S01E02, deselected S01E02, then staged Pilot, 1/1 valid. No journal or source changes. Keyboard focus not confirmed on this revision. |
| #238 `7e508492` | 1,036 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50582510425) | [One checked file reverted, then a lock timeout](history-after.png). The busy message replaced success without exposing the lock path. [Partial outcome](partial.png): two checked, one missing destination, one restored. Narrator not inferred. |
| #240 `029eddd7` | 1,051 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50582513050) | [Manage Presets: baseline above, revised below](presets.png). New Preset reached at minimum; no preset saved. |
| #241 `023b6fc5` | 1,041 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50582515371) | [Baseline, invalid and valid synthetic previews](expression.png). Unbalanced brace diagnosed. Valid result `Breaking Bad - S01E01 - Pilot`. Not a loaded-file or keyboard pass. |
| #242 `db07abb0` | 1,040 | [pass](https://github.com/swigerb/MediaMatch/actions/runs/50582517708) | Pre-existing destination blocked Apply. Exercised Ask, Auto-number, Replace and Skip selection without authorizing a replacement. Inline Skip preserved both files. [Rehearsal shows clipped labels](rehearsal-actions.png) despite nonzero UIA bounds. |
| #245 local `9f4bfb11` | 1,160 | Not dispatched | 3,344 passed including desktop, eight skipped; 136 Pester passed. The same lock-failure, episode count and conflict cases were exercised. The combined tree is not approved for landing. |

Windows declined foreground access for several keyboard and hover steps. No focus, speech, High Contrast, macOS visual or protected-environment approval is inferred from a UIA pattern or a passing test suite. Missing automatable evidence stays with Squad.

## Minimum-size corrections

At 520 x 640 DIP, 144 DPI, the following results held in Light and Dark on each standalone build **and** on combined `be8239a5ef9cd1825fb9a71f91748627b6d95466`. Crops show standalone builds. The links in the first column are successful hosted cross-platform builds.

| Target | Desktop passed | Observations |
|---|---:|---|
| [#238 `688eddbc`](https://github.com/swigerb/MediaMatch/actions/runs/50585271719) | 1,038 | [Search, session list, success, failure and ellipsized Details](history-minimum.png). Sessions had 193 px checked, 107 after success, 136 after lock timeout (previously 60), 80 after [partial completion](partial-minimum.png). No stale success or raw lock path in either error. |
| [#240 `5c910d22`](https://github.com/swigerb/MediaMatch/actions/runs/50585274163) | 1,052 | [Scrolled to the last field, then expanded Options](preset-minimum.png). Keyboard Shortcut ended 36 px above Save/Cancel. UIA opened its menu and exposed Ctrl+Shift+1. No preset saved. |
| [#242 `bb66816d`](https://github.com/swigerb/MediaMatch/actions/runs/50584715994) | 1,040 | All [five recovery actions](conflict-after.png) fit. Choose folder measured 152 x 48 px, Auto-number 147 x 48 and Skip 62 x 47. After resizing and exercising each policy selection, inline Skip preserved both hashes without creating a journal. Selecting Replace did not execute it. |

[24 fresh Settings measurements](final-settings.csv) replace the previous measurements for these three targets and #245. Together with the unchanged four targets in [the earlier receipt](settings-uia.csv), this gives 48 current measurements, not 72 unique cases.

Combined tree `16fb9d2eac5d0e88228197d7ca14c57d5c45c624` includes all seven revised heads, not #235. Release results: App 1,163; Application 971; CLI 168; Commands 152; Core 83; EndToEnd 168; Infrastructure 589; Infrastructure.Unix 34; ShellExtension 19. Total **3,347 passed, eight skipped, zero failed**, plus **136 Pester passes**. The frozen V total is separate: 976 desktop and 258 terminal passes. These are revision-specific test executions, not unique definitions. No evidence from the revised branches changes the disposition of V.

## Final integration decision

The [third review](cycle-3/review.json) cleared [#238](cycle-3/PR238.json), [#240](cycle-3/PR240.json), [#242](cycle-3/PR242.json) and the [combined rehearsal](cycle-3/PR245.json) for integration with the four non-rejected second-review heads. All eight decisions remain **BLOCKED for merge**. Missing evidence includes High Contrast, installed behavior, keyboard and Narrator use, text scaling, Uno/macOS visuals and protected owner sign-off. These are not additional Scout assignments for Candidate V.

After that review, #245 advanced by fast-forward from `80839189` to [the exact reviewed commit](https://github.com/swigerb/MediaMatch/commit/be8239a5ef9cd1825fb9a71f91748627b6d95466). GitHub's PR head and Git tree matched the rehearsal above. [Combined hosted build](https://github.com/swigerb/MediaMatch/actions/runs/50586607582). The original review records are preserved: “unpublished” describes the time of review, and “3347 desktop” in the reviewer's limitations means **3,347 across nine suites, including 1,163 desktop**, not 3,347 desktop tests.

Follow-up on the #240 viewport reading: three seconds after resize, before scrolling, UIA still reported a height of 890 px, extending 230 px into the command area on both builds in both themes. After scrolling to Keyboard Shortcut and expanding Options, the viewport measured 624 px with 36 px clearance in all four runs. The field and its choices were reachable. The initial geometry discrepancy remains open; waiting alone did not remove it.

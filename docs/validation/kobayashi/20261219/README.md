# Candidate V and UX review | 19 December 2026

**Hold #215.** Kobayashi reviewed the submitted evidence independently. The [original review](review.json) contains the findings and ten decisions. Its paths identify local evidence at review time, not public download links. The individual files below reproduce each decision. Neither a local decision nor a passing build grants protected-environment approval.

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

On [#242 `bb66816d`](https://github.com/swigerb/MediaMatch/actions/runs/50584715994), all [five recovery actions](conflict-after.png) fit at 520 x 640 DIP in Light and Dark. Choose folder measured 152 x 48 px, Auto-number 147 x 48 and Skip 62 x 47. After resizing and exercising each policy selection, inline Skip preserved both hashes without creating a journal. Selecting Replace did not execute it. Desktop: 1,040 passed.

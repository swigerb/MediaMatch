# Media Match 1.0 | Owner decisions

## 1. Authorize native review (Overall Gate Evaluation)

- [x] Both [review environments](https://github.com/swigerb/MediaMatch/settings/environments) restrict deployments to the `master` branch. `ux-designer-review` requires the repository owner and has no secrets; `ux-designer-review-token` has no second reviewer gate. The [active master ruleset](https://github.com/swigerb/MediaMatch/rules/30052969) requires **Overall Gate Evaluation** from GitHub Actions.
- [ ] In `ux-designer-review-token` only, set the `COPILOT_REVIEWER_TOKEN` environment secret: fine-grained, this repository only, **Copilot Requests** only. Enter it directly in GitHub; never put the value in chat, the VM, source or a command line.
- [ ] Qualify the **successor's** exact PR and full SHA on the trusted [native review host](../ux-review-gate.md#day-to-day-maintainer-flow). Verify `Clean-Golden` before dispatch. Environment configuration is not approval.

## 2. Decide whether to land the unsigned GitHub candidate

- [x] V: [hosted CI and cross-platform](https://github.com/swigerb/MediaMatch/pull/215#issuecomment-7854014610), [Keaton AC7](https://github.com/swigerb/MediaMatch/pull/215#issuecomment-7853736966), [258 x64 headless tests, including live TVmaze](https://github.com/swigerb/MediaMatch/issues/47#issuecomment-7880325758), [131 kit files verified, not installed](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7868254986). [ARM64 manual PASS stands](https://github.com/swigerb/MediaMatch/blob/5e57b7ad6e9d5f57362811bb39fe750a8092d191/docs/validation/arm64-maintainer-20261219.md); no repeat or reset.
- [x] **20 December: corrected 1.0 successor [#254](https://github.com/swigerb/MediaMatch/pull/254); do not land V.** One commit `1d7303302e09ca7190e32145ce609c8e34b01356` on V addresses the [independent findings](kobayashi/20261219/README.md). Local x64 build: 0 warnings, 0 errors; 979 desktop tests passed. No merge button on #215, #192 or #142.
- [ ] Complete the [successor's seven watched x64 checks](scout/SCOUT-ACTION-REQUIRED.md) and independent review. The handoff binds the newly built x64 installer and full package to their actual SHA-256 values. Do not copy V's verdicts onto new bytes. Keep the existing ARM64 manual pass on record without another Surface run.
- [ ] Land only the qualified successor; dispatch the draft release from its confirmed `master` SHA, then [reconcile both installer hashes](https://github.com/swigerb/MediaMatch/blob/e16a32e1d5d52328f640acc8d24efd7580640afd/docs/validation/candidate-u-native-retest-runbook.md#34-post-landing-identity-binding) before publication. No V dispatch or forced push.

## 3. Picker and Store decisions

- [x] [#235](https://github.com/swigerb/MediaMatch/pull/235) closed without merging. [#221](https://github.com/swigerb/MediaMatch/issues/221) remains open in `lane:post-1.0`.
- [ ] Build the Store upload for the **existing MightyB / Media Match reservation**. From Partner Center confirm **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName and Package Family Name**, plus the last submitted package version (or that none exists). No reuse of another product's identity. [Package qualification](https://github.com/swigerb/MediaMatch/pull/253) is separate from Velopack; the owner publishes in Partner Center.

# Media Match 1.0 | Owner decisions

**20 December 2026 — corrective commits and gated merges authorized; publication on hold.** This supersedes the frozen-V fast-forward and the separate successor landing plan. No direct push to `master`, bypass, release workflow (including draft), signing or Store submission.

## Authorize native review

- [x] Both [review environments](https://github.com/swigerb/MediaMatch/settings/environments) restrict deployments to the `master` branch. `ux-designer-review` requires the repository owner and has no secrets; `ux-designer-review-token` has no second reviewer gate. The [active master ruleset](https://github.com/swigerb/MediaMatch/rules/30052969) requires **Overall Gate Evaluation** from GitHub Actions.
- [ ] In `ux-designer-review-token` only, set the `COPILOT_REVIEWER_TOKEN` environment secret: fine-grained, this repository only, **Copilot Requests** only. Enter it directly in GitHub; never put the value in chat, the VM, source or a command line.
- [ ] Inspect the complete diff and verify custody of `MediaMatch-UX-Review` and `Clean-Golden` (shut down, not saved). From the trusted `master` checkout in elevated PowerShell run `.\infra\ux-runner\hyperv\Invoke-HyperVUxReview.ps1 -PrNumber <N> -HeadSha <full-current-head>` for each qualifying PR. Enter the guest credential only in the local prompt. [Approve the matching deployment](../ux-review-gate.md#day-to-day-maintainer-flow) only after checking PR, SHA and run ID. Require Kobayashi `SIGNED_OFF` and a green **Overall Gate Evaluation**. A new head needs new evidence.

## Landing order and witness decision

- [x] Use [#215](https://github.com/swigerb/MediaMatch/pull/215) **after** fixing and independently verifying History, focus and conflict actions. Neither `e16a32e1` nor the [parallel #254 kit](https://github.com/swigerb/MediaMatch/pull/254#issuecomment-7889772287) qualifies a different head. [ARM64 manual PASS stands](https://github.com/swigerb/MediaMatch/blob/5e57b7ad6e9d5f57362811bb39fe750a8092d191/docs/validation/arm64-maintainer-20261219.md); no repeat or reset.
- [ ] Witness the [seven installed x64 checks](scout/SCOUT-ACTION-REQUIRED.md) on the approved private kit, including ProcMon before Setup, Explorer, Narrator, both uninstall baselines and the preview upgrade. No substitution or waiver.
- [x] Regular merge commits only, **#215 → #245 → #253 → #250**, each after all required checks pass. Rebuild and test `master` after each. Close #142 with #215; close #232–#234, #238 and #240–#242 only against the #245 merge SHA. Preserve #249 in #253. #192, #235, #251 and #252 are closed. #221 stays deferred and excluded.

## Separate release authorizations

- [ ] For the MightyB / Media Match reservation only, confirm **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName, Package Family Name** and an increasing `Major.Minor.Build.0` version. Real-identity packaging, signing, guest qualification, WACK and submission remain [external Store gates](https://github.com/swigerb/MediaMatch/issues/38), separate from unsigned Velopack.
- [ ] Review the final `master` SHA, private installer digest and [evidence](kobayashi/20261219/README.md). Give separate explicit authorization before any release dispatch, signing or Store submission. Merging does not authorize publication.

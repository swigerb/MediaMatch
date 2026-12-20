# Media Match 1.0 | Owner decisions

**20 December 2026 — corrective commits and gated merges authorized; publication on hold.** This supersedes the frozen-V fast-forward and the separate successor landing plan. No direct push to `master`, bypass, release workflow (including draft), signing or Store submission.

## Authorize native review

- [x] Both [review environments](https://github.com/swigerb/MediaMatch/settings/environments) restrict deployments to the `master` branch. `ux-designer-review` requires the repository owner and has no secrets; `ux-designer-review-token` has no second reviewer gate. The [active master ruleset](https://github.com/swigerb/MediaMatch/rules/30052969) requires **Overall Gate Evaluation** from GitHub Actions.
- [x] GitHub lists `COPILOT_REVIEWER_TOKEN` in [ux-designer-review-token](https://github.com/swigerb/MediaMatch/settings/environments/31492848717/edit) only, not at repository level or in the approval environment. This verifies placement, not authentication. Only the protected hosted job can confirm use. [Setup and rotation](../ux-review-gate.md#3-protect-the-github-environments).
- [ ] Inspect the complete diff. Confirm exclusive custody and a **shut-down** `MediaMatch-UX-Review` and `Clean-Golden` (both last observed **Saved**). Don't discard saved work. In elevated PowerShell on the trusted `master` checkout, run the following for #215. Enter the guest credential only in the local prompt. [Approve the matching deployment](../ux-review-gate.md#day-to-day-maintainer-flow) after checking PR, SHA and run ID. Require Kobayashi `SIGNED_OFF` and a green **Overall Gate Evaluation** for each qualifying head. Never reuse an approval after a push.

```powershell
.\infra\ux-runner\hyperv\Invoke-HyperVUxReview.ps1 -PrNumber 215 -HeadSha 1d128272665105de71c80bf641da5742c7db9a48
```

## Landing order and witness decision

- [x] Use [corrected #215](https://github.com/swigerb/MediaMatch/pull/215) at `1d128272` subject to the remaining gates. [Keaton cleared the code](kobayashi/20261219/README.md#corrected-x64-candidate); the [protected gate is blocked](https://github.com/swigerb/MediaMatch/actions/runs/50660892274/job/156323228965). [ARM64 manual PASS stands](arm64-maintainer-20261219.md); no repeat or reset.
- [ ] Arrange private transfer of the staged `private-v-1d128272\PC-X64` kit and witness [seven installed x64 checks](scout/SCOUT-ACTION-REQUIRED.md) on three independent clean images (**0/7**). Supply the [original Candidate S preview.9](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7812370674) for image C. No substitute, waiver or #254 install.
- [x] Regular merge commits only, **#215 → #245 → #253 → #250**, each after all required checks pass. Rebuild and test `master` after each. Close #142 with #215; close #232–#234, #238 and #240–#242 only against the #245 merge SHA. Preserve #249 in #253. #192, #235, #251 and #252 are closed. #221 stays deferred and excluded.

## Separate release authorizations

- [ ] **Hold #253 for a policy decision.** The 1.0 decision keeps external Store gates separate from Velopack. [#256 changed #253](https://github.com/swigerb/MediaMatch/pull/253#issuecomment-7893585565) to require same-source x64 and ARM64 WACK evidence before **any** Windows draft. Confirm that new dependency or authorize a separate reviewed correction preserving Store qualification. Neither check has been bypassed. Private packaging still works independently.
- [ ] For the MightyB / Media Match reservation only, confirm **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName, Package Family Name** and an increasing `Major.Minor.Build.0` version. Real-identity packaging, signing, guest qualification, WACK and submission remain [external Store gates](https://github.com/swigerb/MediaMatch/issues/38).
- [ ] Review the final `master` SHA, private installer digest and [evidence](kobayashi/20261219/README.md). Give separate explicit authorization before any release dispatch, signing or Store submission. Merging does not authorize publication.

# Media Match 1.0 | Owner decisions

**20 December 2026 — corrective commits and gated merges authorized; publication on hold.** This supersedes the frozen-V fast-forward and the separate successor landing plan. No direct push to `master`, bypass, release workflow (including draft), signing or Store submission.

## Authorize native review

- [x] Both [review environments](https://github.com/swigerb/MediaMatch/settings/environments) restrict deployments to the `master` branch. `ux-designer-review` requires the repository owner and has no secrets; `ux-designer-review-token` has no second reviewer gate. The [active master ruleset](https://github.com/swigerb/MediaMatch/rules/30052969) requires **Overall Gate Evaluation** from GitHub Actions.
- [x] GitHub lists `COPILOT_REVIEWER_TOKEN` in [ux-designer-review-token](https://github.com/swigerb/MediaMatch/settings/environments/31492848717/edit) only, not at repository level or in the approval environment. This verifies placement, not authentication. Only the protected hosted job can confirm use. [Setup and rotation](../ux-review-gate.md#3-protect-the-github-environments).
- [ ] **Do not approve `1d128272`.** Wait for a reviewed replacement, then inspect the complete diff. Confirm exclusive custody and a **shut-down** `MediaMatch-UX-Review` and `Clean-Golden` (both last observed **Saved**). Don't discard saved work. Use the [elevated host procedure](../ux-review-gate.md#day-to-day-maintainer-flow) from trusted `master`. Enter guest credentials only at the local prompt. Approve only the matching PR, SHA and run ID. Require Kobayashi `SIGNED_OFF` and a green **Overall Gate Evaluation** on each qualifying head. Never reuse an approval after a push.

## Landing order and witness decision

- [ ] [#215 is on hold](https://github.com/swigerb/MediaMatch/pull/215#issuecomment-7894694665). The [first local replacement](kobayashi/20261219/README.md#v-safety-review) fixed the delayed refresh but failed independent review. Do not approve or install it. [ARM64 manual PASS stands](arm64-maintainer-20261219.md); no repeat or reset.
- [ ] **No kit transfer yet.** Witness [seven installed x64 checks](scout/SCOUT-ACTION-REQUIRED.md) on three independent clean images (**0/7**) only after replacement hashes are published. Supply the [original Candidate S preview.9](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7812370674) for image C. No substitute, waiver or #254 install.
- [x] Regular merge commits only, **#215 → #245 → #253 → #250**, each after all required checks pass. Rebuild and test `master` after each. Close #142 with #215; close #232–#234, #238 and #240–#242 only against the #245 merge SHA. [#249 is preserved in #253](https://github.com/swigerb/MediaMatch/pull/249#issuecomment-7895239441) and closed. #192, #235, #251 and #252 are closed. #221 stays deferred and excluded.

## Separate release authorizations

- [ ] **Hold #253 for a policy decision.** The 1.0 decision keeps external Store gates separate from Velopack. [#256 changed #253](https://github.com/swigerb/MediaMatch/pull/253#issuecomment-7893585565) to require same-source x64 and ARM64 WACK evidence before **any** Windows draft. Confirm that new dependency or authorize a separate reviewed correction preserving Store qualification. Neither check has been bypassed. Private packaging still works independently.
- [ ] For the MightyB / Media Match reservation only, confirm **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName, Package Family Name** and an increasing `Major.Minor.Build.0` version. Real-identity packaging, signing, guest qualification, WACK and submission remain [external Store gates](https://github.com/swigerb/MediaMatch/issues/38).
- [ ] Review the final `master` SHA, private installer digest and [evidence](kobayashi/20261219/README.md). Give separate explicit authorization before any release dispatch, signing or Store submission. Merging does not authorize publication.

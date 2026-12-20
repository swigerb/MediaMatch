# Media Match 1.0 | Owner decisions

**20 December 2026 — landing blocked.** No direct push, bypass, release dispatch (even a draft), signing or Store submission.

## Resolve the engineering stop first

- [ ] **[#215](https://github.com/swigerb/MediaMatch/pull/215) / [#138](https://github.com/swigerb/MediaMatch/issues/138): [three safety rejections](kobayashi/20261219/README.md#final-v-safety-decision).** On `cedce012`, a retry could revive a canceled selection or send A when only B was selected. Only mocks received operations. Authorize a separately scoped repair by an uninvolved engineer with independent review, or keep 1.0 on hold. No fourth attempt, self-revision or waiver.

## Authorize native review only after remediation

- [x] Both [environments](https://github.com/swigerb/MediaMatch/settings/environments) are `master`-only. `ux-designer-review` requires owner approval and has no secrets. Only `ux-designer-review-token` lists `COPILOT_REVIEWER_TOKEN`, without a second approval. [Placement verified](../ux-review-gate.md#3-protect-the-github-environments), authentication untested.
- [ ] **Do not approve `1d128272`.** For a reviewed replacement, confirm exclusive custody and a **shut-down** `MediaMatch-UX-Review` and `Clean-Golden` (both last **Saved**). Don't discard saved work. Follow the [elevated procedure](../ux-review-gate.md#day-to-day-maintainer-flow) from trusted `master`. Enter guest credentials locally only. Inspect the diff and approve only the matching PR, SHA and run ID. Require exact-head Kobayashi `SIGNED_OFF` and green [Overall Gate Evaluation](https://github.com/swigerb/MediaMatch/rules/30052969).

## Landing order and witness decision

- [ ] **No transfer.** Witness [x64 checks (0/7)](scout/SCOUT-ACTION-REQUIRED.md) on three clean images only after a replacement guide and approved hashes exist. Supply [original Candidate S](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7812370674) for C. [ARM64 PASS stands](arm64-maintainer-20261219.md); no repeat or reset.
- [x] Regular merges to `master` only: **#215 → #245 → #253 → #250**. All checks green first; rebuild and test after each. Close #142 with #215; #232–#234, #238 and #240–#242 with #245's merge SHA. [#249 is in #253](https://github.com/swigerb/MediaMatch/pull/249#issuecomment-7895239441). #192, #235, #249, #251 and #252 closed. #221 deferred.

## Separate release authorizations

- [ ] **Hold #253.** [#256](https://github.com/swigerb/MediaMatch/pull/253#issuecomment-7893585565) requires same-source x64 and ARM64 Store WACK before **any** Windows draft, contrary to Velopack independence. Confirm that dependency or authorize a separately reviewed correction preserving Store qualification.
- [ ] [MightyB / Media Match only](https://github.com/swigerb/MediaMatch/issues/38): confirm **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName, Package Family Name** and an increasing `Major.Minor.Build.0`. Real packaging, signing, guest qualification, WACK and submission remain external.
- [ ] Review the final `master` SHA, private installer digest and [evidence](kobayashi/20261219/README.md) before separately authorizing publication.

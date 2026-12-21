# Media Match 1.0 | Owner decisions

**21 December 2026 UTC — landing blocked.** No bypass, release dispatch (even a draft), signing or Store submission.

## Resolve the engineering stop first

- [ ] **[#215](https://github.com/swigerb/MediaMatch/pull/215) / [#138](https://github.com/swigerb/MediaMatch/issues/138): [three safety rejections](kobayashi/20261219/README.md#final-v-safety-decision).** On `cedce012`, a retry sent Move for A to a mock after selecting only B. Authorize an uninvolved engineer to redesign how Rename tracks the active selection, with independent review, or keep 1.0 on hold. No fourth attempt or waiver.

## Authorize native review only after remediation

- [x] Both [UX environments](https://github.com/swigerb/MediaMatch/settings/environments) are `master`-only. `ux-designer-review` requires owner approval and has no secrets. Only `ux-designer-review-token` lists `COPILOT_REVIEWER_TOKEN`. [Placement verified](../ux-review-gate.md#3-protect-the-github-environments), authentication untested.
- [ ] **Do not approve `1d128272`.** For a reviewed replacement, confirm exclusive custody and a **shut-down** `MediaMatch-UX-Review` and `Clean-Golden` (both last **Saved**). Preserve saved work. Follow the [elevated procedure](../ux-review-gate.md#day-to-day-maintainer-flow) from trusted `master`. Enter guest credentials locally only. Approve only the reviewed PR, SHA and run ID. Require exact-head Kobayashi `SIGNED_OFF` and green [Overall Gate Evaluation](https://github.com/swigerb/MediaMatch/rules/30052969).

## Landing order and witness decision

- [ ] **No transfer.** Witness [x64 checks (0/7)](scout/SCOUT-ACTION-REQUIRED.md) on three clean images only after a replacement guide and approved hashes exist. Supply [original Candidate S](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7812370674) for C. [ARM64 PASS stands](arm64-maintainer-20261219.md); no repeat or reset.
- [x] Regular merges to `master` only: **#215 → #245 → #253 → #250**. All checks green first; rebuild and test after each. Close #142 with #215; #232–#234, #238 and #240–#242 with #245's merge SHA. #221 stays deferred.

## Separate release authorizations

- [ ] **Hold #253.** [#256](https://github.com/swigerb/MediaMatch/pull/253#issuecomment-7893585565) requires same-source x64 and ARM64 Store WACK before **any** Windows draft, contrary to Velopack independence. Confirm that dependency or authorize a separately reviewed correction preserving Store qualification.
- [ ] **[MightyB / Media Match](https://github.com/swigerb/MediaMatch/issues/38#issuecomment-7900143311):** in Partner Center > Product identity, confirm **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName, Package Family Name**. Confirm `1.0.0.0` is the first or a higher version. Use the [private reservation file](https://github.com/swigerb/MediaMatch/blob/f37999acf5f5174ec35454fd8dc554d9fc688d1c/docs/distribution/store-qualification.md#provision-before-enabling-the-workflow), not credentials.
- [ ] [#253 includes #249 and Scout's #257](kobayashi/20261219/README.md#store-packaging-rehearsal). **WACK 0/2.** Authorize only new integrated `master` bytes, separate test-signed copies and protected native guests. Approve the listing, privacy URL, screenshots and final digests before any separate publication decision.

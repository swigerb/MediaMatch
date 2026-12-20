# Media Match 1.0 | Owner decisions

## 1. Authorize native review (Overall Gate Evaluation)

In [Settings > Environments](https://github.com/swigerb/MediaMatch/settings/environments), choose **New environment** for each name below. Under **Deployment branches and tags**, select **Selected branches and tags**, add **Branch** `master` only, and save. [Protection rules](../ux-review-gate.md#3-protect-the-github-environments):

- [ ] `ux-designer-review`: require authorized native reviewers; **no secrets**.
- [ ] `ux-designer-review-token`: no second reviewer gate. Under **Environment secrets** add `COPILOT_REVIEWER_TOKEN`, fine-grained, this repository only, **Copilot Requests** only. Never put its value in the VM, repository, command line or report.
- [ ] After inspecting each diff, use the [elevated host procedure](../ux-review-gate.md#day-to-day-maintainer-flow) for that exact PR/head and approve its deployment. Require the GitHub Actions **Overall Gate Evaluation** on `master`. Environment creation alone is not sign-off.

## 2. Decide whether to land the unsigned GitHub candidate

- [x] V: [hosted CI and cross-platform](https://github.com/swigerb/MediaMatch/pull/215#issuecomment-7854014610), [Keaton AC7](https://github.com/swigerb/MediaMatch/pull/215#issuecomment-7853736966), [terminal replay](https://github.com/swigerb/MediaMatch/issues/47#issuecomment-7868153727), [x64 kit integrity](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7868254986). [ARM64 manual PASS stands](https://github.com/swigerb/MediaMatch/blob/5e57b7ad6e9d5f57362811bb39fe750a8092d191/docs/validation/arm64-maintainer-20261219.md); no repeat or reset.
- [ ] **Hold** until [seven x64 exceptions](scout/SCOUT-ACTION-REQUIRED.md) and remaining evidence gaps have explicit dispositions, both architectures have [exact-build designer decisions](https://github.com/swigerb/MediaMatch/blob/e16a32e1d5d52328f640acc8d24efd7580640afd/docs/validation/candidate-v-native-retest-delta.md#exact-build-verdict-and-d-q8-gate), and you approve landing. Record unavailable installed identity separately; never infer it from a manual pass.
- [ ] Only then, from a trusted `swigerb/MediaMatch` checkout, run PowerShell 7 below. **No merge button** on #215, #192 or #142; no force, evidence commits or gate bypass.

```powershell
$v = 'e16a32e1d5d52328f640acc8d24efd7580640afd'
git fetch origin master swigerb-integration-1-1
if ($LASTEXITCODE -or (git rev-parse origin/master) -ne '2b3c159e64892c67b15b752f0a1d9898f57a71cf' -or
    (git rev-parse origin/swigerb-integration-1-1) -ne $v) { throw 'Stop: unexpected refs' }
git merge-base --is-ancestor origin/master $v && git push origin "${v}:refs/heads/master"
if ($LASTEXITCODE -or (gh api repos/swigerb/MediaMatch/git/ref/heads/master --jq .object.sha) -ne $v) { throw 'Stop: landing not confirmed' }
gh workflow run release-windows.yml -R swigerb/MediaMatch --ref master -f source_sha=$v -f create_draft=true -f prerelease=false
```

Reconcile both draft installer hashes per [IDENTITY-POST](https://github.com/swigerb/MediaMatch/blob/e16a32e1d5d52328f640acc8d24efd7580640afd/docs/validation/candidate-u-native-retest-runbook.md#34-post-landing-identity-binding). Publication needs separate approval.

## 3. Choose one option per line

- **#221 / #235**: [ ] **Defer picker to post-1.0 and close rejected #235** (recommended; keep #241 and #245 independent) or [ ] authorize a new narrow PR for [both isolated fixes](https://github.com/swigerb/MediaMatch/issues/221#issuecomment-7861704976), resolving #231 row-key conflicts with fresh review.
- **#38 / #246**: [ ] Hold Store binding or [ ] confirm these six **non-secret** values from MightyB's **Media Match** product in Partner Center: **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName, Package Family Name**. MSIX qualification and submission are separate from this draft.

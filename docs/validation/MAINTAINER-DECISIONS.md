# Media Match 1.0 | Owner decisions

## 1. Authorize native review (Overall Gate Evaluation)

In [Settings > Environments](https://github.com/swigerb/MediaMatch/settings/environments), choose **New environment** for each name below. Under **Deployment branches and tags**, select **Selected branches and tags**, add **Branch** `master` only, and save. [Protection rules](../ux-review-gate.md#3-protect-the-github-environments):

- [ ] `ux-designer-review`: require authorized native reviewers; **no secrets**.
- [ ] `ux-designer-review-token`: no second reviewer gate. Under **Environment secrets** add `COPILOT_REVIEWER_TOKEN`, fine-grained, this repository only, **Copilot Requests** only. Never put its value in the VM, repository, command line or report.
- [ ] After inspecting each diff, use the [elevated host procedure](../ux-review-gate.md#day-to-day-maintainer-flow) from a trusted `master` checkout. For V, run `.\infra\ux-runner\hyperv\Invoke-HyperVUxReview.ps1 -PrNumber 215 -HeadSha e16a32e1d5d52328f640acc8d24efd7580640afd -WhatIf`. If the dedicated host lacks `Clean-Golden`, **stop**; a saved VM is not that checkpoint. After preflight succeeds, repeat without `-WhatIf` and approve that deployment. For UX PRs substitute the reviewed PR and its live full SHA. Require **Overall Gate Evaluation** from GitHub Actions on `master`; creating the environments is not sign-off.

## 2. Decide whether to land the unsigned GitHub candidate

- [x] V: [hosted CI and cross-platform](https://github.com/swigerb/MediaMatch/pull/215#issuecomment-7854014610), [Keaton AC7](https://github.com/swigerb/MediaMatch/pull/215#issuecomment-7853736966), [258 x64 headless tests, including live TVmaze](https://github.com/swigerb/MediaMatch/issues/47#issuecomment-7880325758), [131 kit files verified, not installed](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7868254986). [ARM64 manual PASS stands](https://github.com/swigerb/MediaMatch/blob/5e57b7ad6e9d5f57362811bb39fe750a8092d191/docs/validation/arm64-maintainer-20261219.md); no repeat or reset.
- [ ] **HOLD.** [Kobayashi: x64 NOT_SIGNED_OFF; ARM64 design evidence BLOCKED](kobayashi/20261219/README.md). Stale History success, cancel/Undo/History focus and clipped conflict actions require a successor or explicit owner disposition. Neither [seven x64 exceptions](scout/SCOUT-ACTION-REQUIRED.md) nor environment setup fixes them. Require [D-Q8](https://github.com/swigerb/MediaMatch/blob/e16a32e1d5d52328f640acc8d24efd7580640afd/docs/validation/candidate-v-native-retest-delta.md#exact-build-verdict-and-d-q8-gate) and landing approval. **Never run these commands for a successor.**
- [ ] Only then, from a trusted `swigerb/MediaMatch` checkout, run PowerShell 7 below. **No merge button** on #215, #192 or #142; no force, evidence commits or gate bypass.

```powershell
$v = 'e16a32e1d5d52328f640acc8d24efd7580640afd'
$repo = 'https://github.com/swigerb/MediaMatch.git'
git fetch $repo refs/heads/master:refs/remotes/origin/master refs/heads/swigerb-integration-1-1:refs/remotes/origin/swigerb-integration-1-1
if ($LASTEXITCODE -or (git rev-parse origin/master) -ne '2b3c159e64892c67b15b752f0a1d9898f57a71cf' -or
    (git rev-parse origin/swigerb-integration-1-1) -ne $v) { throw 'Stop: unexpected refs' }
git merge-base --is-ancestor origin/master $v && git push $repo "${v}:refs/heads/master"
if ($LASTEXITCODE -or (gh api --hostname github.com repos/swigerb/MediaMatch/git/ref/heads/master --jq .object.sha) -ne $v) { throw 'Stop: landing not confirmed' }
gh workflow run release-windows.yml -R github.com/swigerb/MediaMatch --ref master -f source_sha=$v -f create_draft=true -f prerelease=false
```

Reconcile both draft installer hashes per [IDENTITY-POST](https://github.com/swigerb/MediaMatch/blob/e16a32e1d5d52328f640acc8d24efd7580640afd/docs/validation/candidate-u-native-retest-runbook.md#34-post-landing-identity-binding). Publication needs separate approval.

## 3. Choose one option per line

- **#221 / #235**: [ ] **Defer picker to post-1.0 and close rejected #235** (recommended; keep #241 and #245 independent) or [ ] authorize a new narrow PR for [both isolated fixes](https://github.com/swigerb/MediaMatch/issues/221#issuecomment-7861704976), resolving #231 row-key conflicts with fresh review.
- **#38 / #246**: [ ] Hold Store binding or [ ] confirm these six **non-secret** values from MightyB's **Media Match** product in Partner Center: **Display Name, Store ID, Identity/Name, Identity/Publisher, PublisherDisplayName, Package Family Name**. MSIX qualification and submission are separate from this draft.

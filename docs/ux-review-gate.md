# Windows 11 UX review gate

MediaMatch keeps deterministic UX checks on hosted GitHub Actions runners and accepts interactive
designer approval only from a protected, disposable Windows 11 Hyper-V target. The self-hosted VM
job produces untrusted capture evidence. A separate, clean GitHub-hosted runner verifies the
evidence artifact digest, computes the PR diff from Git, runs the independent reviewer, assembles
the sign-off, and is the only job with the reviewer token. A `windows-latest` capture is
informational because that runner is Windows Server and cannot satisfy the native Windows 11
requirement.

The trusted default branch is discovered at runtime. It is currently `master`; scripts and
workflows do not hard-code `main` or `master`.

## One-time repository and host setup

### 1. Prepare an isolated Hyper-V host

Use a dedicated Hyper-V host and a NAT-only or otherwise isolated virtual switch for the VM. Do
not connect the review VM to the maintainer LAN. Enhanced Session Mode is not the review transport;
the orchestrator uses Hyper-V PowerShell Direct and requires an interactive desktop session.

Create a Generation 2 VM named `MediaMatch-UX-Review`, install a supported Windows 11 Workstation
edition, and create the standard local user `uxrunner`. Install the VM from trusted media, apply
Windows updates, and then remove every host-facing attachment:

- No pass-through physical disks. Keep only a VM-owned VHDX.
- No physical DVD drive. An installation ISO must be detached after installation.
- Guest Service Interface disabled:

  ```powershell
  Disable-VMIntegrationService -VMName 'MediaMatch-UX-Review' -Name 'Guest Service Interface'
  ```

- No folder shares, mapped host drives, clipboard redirection, or enhanced-session clipboard use.
- No repository token, runner token, SSH key, or browser session in the golden image.

Set the deterministic display size on the Hyper-V host:

```powershell
Set-VMVideo -VMName 'MediaMatch-UX-Review' `
  -HorizontalResolution 1920 -VerticalResolution 1080
```

### 2. Prepare the golden guest

Start the VM, log in to `uxrunner`, and run PowerShell as an administrator. Copy the repository's
`infra\ux-runner\hyperv\` directory into the guest, or otherwise expose only those trusted scripts.
Run:

```powershell
.\Initialize-UxReviewVmGuest.ps1 -UserName 'uxrunner'
```

The script validates Windows 11 Workstation (`ProductType 1`, build 22000 or newer), verifies the
winget package IDs, sets 100% scaling and machine target markers, installs Copilot/WinUI plugins,
keeps power and screen-lock behavior compatible with an interactive review, and pre-stages an
unconfigured Actions runner. The runner version and SHA-256 are pinned; a download mismatch stops
preparation.

The installed runner must have no `.runner` or credential files. The initialization script never
receives a GitHub token and never registers the runner.

Configure auto-logon for `uxrunner` with Sysinternals Autologon. Do not put a plaintext password in
the Winlogon registry or in this repository. Sign out and back in until `uxrunner` owns an active
interactive Session 1 desktop. Verify that the WinUI app can create a normal desktop window in that
session.

Shut the VM down from the golden `uxrunner` desktop and create the checkpoint from the clean state:

```powershell
Checkpoint-VM -Name 'MediaMatch-UX-Review' -SnapshotName 'Clean-Golden'
```

Keep the checkpoint owner-only on the Hyper-V host. Do not create the checkpoint after a review;
the orchestrator reverts to it after every run.

### 3. Protect the GitHub environments

Create the `ux-designer-review` GitHub Environment with:

- Deployment branches restricted to the repository default branch (`master` now).
- Required reviewers authorized to approve native designer runs.
- No repository or reviewer token. This environment protects the self-hosted VM job.

Create a second environment named `ux-designer-review-token` with:

- Deployment branches restricted to the repository default branch (`master` now).
- No additional required-reviewer approval. The `ux-designer-review` approval already authorized
  the exact revision before the self-hosted job can run.
- The `COPILOT_REVIEWER_TOKEN` environment secret, used only by the clean hosted sign-off job.

To create or rotate the reviewer secret:

1. Open the [fine-grained token form](https://github.com/settings/personal-access-tokens/new).
   Choose your personal account as **Resource owner**, set an expiration, and choose
   **Only select repositories** > **swigerb/MediaMatch**.
2. In **Permissions** on that form, select **Account** if there are two tabs. If you see
   **No account permissions added yet**, you're already there. The number is a count.
   Click **+ Add permissions** on the right and select **Copilot Requests** only.
   Don't add **Copilot agent settings** or extra repository permissions. This is an
   [account permission](https://docs.github.com/en/copilot/how-tos/copilot-cli/set-up-copilot-cli/authenticate-copilot-cli#authenticating-with-environment-variables),
   not a setting on your profile's Account page.
3. Generate the token. In a separate tab, open [MediaMatch environments](https://github.com/swigerb/MediaMatch/settings/environments)
   > **ux-designer-review-token** > **Environment secrets**. Choose **Add environment secret**
   or edit the existing secret. Set **Name** to `COPILOT_REVIEWER_TOKEN`, paste the token only
   in **Value**, and save. Never put it in chat, source, a screenshot or a command line.
   Seeing the name in the list confirms storage, not that the reviewer can authenticate.

The token cannot be replaced by `GITHUB_TOKEN`; repository checkout steps persist no credentials.
Do not place a PAT in the VM, runner configuration, or the `ux-designer-review` environment.

### 4. Require the gate

Configure a repository ruleset for the protected default branch:

- Require the `Overall Gate Evaluation` check from the `UX audit` workflow.
- Pin that required check to the **GitHub Actions** app as its source.
- Require code-owner review for the paths in `.github/CODEOWNERS`.
- Require approval for workflows from all outside collaborators, including forks, before they can
  run.

`CODEOWNERS` is advisory without the ruleset. The pull request cannot satisfy its own gate:
`ux-designer-review.yml` must exist on the default branch before an authorized run can produce
trusted evidence.

Changes under `docs/validation/` also start the PR audit, even if the PR contains only release
evidence. This gives the protected review a PR run to re-evaluate. Neither a `NOT_APPLICABLE`
static result nor the manual `ux-audit / overall-gate` status replaces the required GitHub
Actions check.

## Day-to-day maintainer flow

1. Inspect the complete PR diff for untrusted commands, scripts, dependencies, and prompt-injection
   content before authorizing a run. Never run the orchestrator for an unreviewed PR.
2. From an elevated Hyper-V maintainer shell, run the exact revision:

   ```powershell
   .\infra\ux-runner\hyperv\Invoke-HyperVUxReview.ps1 -PrNumber <N> -HeadSha <SHA>
   ```

   The script prompts for a Hyper-V PowerShell Direct credential. It resolves the repository's
   default branch, checks `gh auth status`, verifies the live PR head, inspects VM attachments and
   the checkpoint, and refuses to continue while any unrelated queued, waiting, pending, or
   requested run exists.
3. Confirm the protected environment approval. The orchestrator dispatches the trusted
   `ux-designer-review.yml`, prints the run link, and waits for the `ux-designer-review` deployment
   to be approved. Only after the review job is queued does it mint a single-use JIT runner
   configuration on the host, write it to an ACL-restricted guest file, add a unique `ux-<id>`
   label to that runner, start it in the interactive `uxrunner` task, and verify that the expected
   workflow job was assigned to that exact runner. The same label is required by the VM job, so an
   unrelated queued workflow cannot consume the one-shot registration.
4. Wait for the VM evidence job to finish. As soon as it completes, the orchestrator turns off and
   reverts the VM. The clean hosted job then verifies the VM artifact bytes, runs the reviewer, and
   assembles and uploads the sign-off. The report job re-evaluates the PR check only after the
   authorization and relevant jobs have run.
5. Wait for the PR check to turn green. The normal hosted job's Windows Server capture remains
   informational and cannot replace native sign-off.
6. Treat the approval as SHA-specific. Any follow-up push invalidates it with `STALE_EVIDENCE`; run
   the command again only after reviewing the new diff.

For a read-only safety check of the host and PR:

```powershell
.\infra\ux-runner\hyperv\Invoke-HyperVUxReview.ps1 `
  -PrNumber <N> -HeadSha <SHA> -WhatIf
```

`-WhatIf` performs preflight reads and then stops before dispatch, checkpoint restoration, JIT
generation, or VM start.

## Gate evidence and failure precedence

The self-hosted VM job captures target facts before checking out PR code. It then:

1. Checks out trusted `.github` tooling from the default-branch run SHA.
2. Checks out the PR only as untrusted data under `pr_under_test`.
3. Runs the static audit over changed files. The VM does not supply the review diff.
4. Restores and builds the PR with shared compilation disabled. The repository has no
   `packages.lock.json`, so `--locked-mode` is intentionally unavailable and is not claimed.
5. Captures all six Light/Dark default, minimum, and maximized views plus UIA output.
6. Fails the VM job if build-server, compiler, MediaMatch, or PR-rooted processes remain, then
   re-verifies the trusted capture tooling.
7. Uploads the capture bundle as **untrusted evidence**, after the pre-build attestation was
   already uploaded. The VM job holds no reviewer token and is not a sign-off authority.

The clean job is the trust boundary. It:

1. Checks out trusted `.github` tooling from the default-branch workflow run SHA.
2. Downloads the VM evidence and attestation by artifact ID and verifies the upload-action SHA-256
   digest for each ZIP before reading any entry.
3. Fetches the authorized base commit and `refs/pull/<N>/head` from the base repository into a
   fresh bare Git repository. It checks both commit IDs against the authorization job's pins,
   computes the complete three-dot diff from the unique merge base to that head, and removes the
   bare repository. It never checks out or executes PR files. A moved head, missing revision,
   ambiguous or missing merge base, Git failure, or empty diff stops review without a VM fallback.
4. Creates a fresh review directory with that diff and only the required `result.json`, six PNGs,
   six UIA inspections, and separate `target-attestation.json`. Missing, duplicate, or empty
   required entries block review. A VM-supplied `complete-diff.txt` or other extra file is ignored.
5. Installs Copilot CLI and the `winui@awesome-copilot` and `winappcli@awesome-copilot` plugins.
   Runs `ux-designer-reviewer` with only the prepared directory added to its trusted tooling
   workspace. All PR content, including the cleanly computed diff text, is untrusted data.
6. Re-derives `review.scope` from the files actually present: exactly six captured states, their
   UIA output, and the complete diff must exist for `full`.
7. Maps only the normalized reviewer verdict. A blocker or wrong scope cannot be hidden by
   `rawVerdict`; `raw_verdict` is audit data, never approval input.
8. Checks the Git diff's SHA-256 before review and again at assembly. The sign-off manifest
   records the authorized base, head and digest in `review_diff`, alongside the VM evidence and
   attestation artifact IDs and digests. Sign-off and attestation artifacts are retained for 30 days.

The verifier retrieves artifacts only from the GitHub Actions API. It checks run path, default-branch
origin, event, repository, reachable SHA, actor authorization, exact PR/SHA binding, contract hash,
artifact integrity, the pre-build target attestation, full review scope, and the independent verdict.
The newest trusted run for the exact revision decides; an older approval cannot be selected later.
The verifier requires the manifested `complete-diff.txt` to match the clean digest and head
binding. Re-run reviews produced before `review_diff` was available; they fail `INTEGRITY_FAILURE`.

Machine-readable codes, in precedence order:

| Code | Meaning |
| --- | --- |
| `STATIC_BLOCKED` | Trusted static evidence is missing, invalid, or contains a blocker. |
| `MISSING_SIGNOFF` | No usable sign-off artifact exists. |
| `STALE_EVIDENCE` | The review is for an earlier PR head. |
| `UNTRUSTED_PROVENANCE` | The run, actor, contract, workflow, repository, or PR binding is not trusted. |
| `INTEGRITY_FAILURE` | Schema, manifest, hashes, attestation, or run conclusion is invalid. |
| `WRONG_TARGET` | The target is not disposable native Windows 11 Workstation in an interactive Session >= 1. |
| `SCOPED_REVIEW_REJECTED` | The reviewer had only partial capture or diff evidence. |
| `NOT_SIGNED_OFF` | The independent reviewer did not execute or did not return approval. |
| `REVIEWER_REJECTED` | The independent reviewer returned `NOT_SIGNED_OFF` after execution. |

## Live proof checklist

After this PR is on the default branch, use an active UX PR such as #96:

- [ ] Inspect the active PR diff and record the exact live head SHA.
- [ ] Run the Hyper-V command and approve the protected environment deployment.
- [ ] Verify all six captures are present and `review.scope` is `full`.
- [ ] Verify the `Overall Gate Evaluation` job in the pull request's `UX audit` run is green for that SHA.
- [ ] Push a follow-up commit to the test PR.
- [ ] Verify the former approval produces `STALE_EVIDENCE`.
- [ ] Re-run the review for the new head and obtain a new `SIGNED_OFF` artifact.

## Residual risks

- PR code and the Actions runner share the `uxrunner` guest account. PR code could read the job
  runtime token or interfere with artifact uploads. The capture job has only `contents: read`,
  no reviewer secret and no `GH_TOKEN`. A separate low-privilege build account is **not provisioned**.
  That requires guest-side identity and ACL provisioning, isolation from the runner's processes,
  token and files, and validation of the handoff to interactive capture. Do not pass additional
  credentials to the workflow or assume that a checkpoint provides account isolation.
- The review VM restores and builds untrusted PR code. Diff inspection remains a mandatory human
  precondition; the checkpoint is not a substitute for that review. The build runs without the
  reviewer token and the sign-off work occurs on a clean hosted runner, but PR code can still forge
  the `result.json` capture statuses, screenshots and UIA output while it runs in the VM. Archive
  digests verify transport integrity, not the truth of those guest assertions. The independent
  Git diff does not constitute native sign-off.
- Screenshots remain PR-forgeable unless captured host-side. A future hardening option is to use
  Hyper-V video/thumbnail capture on the orchestrator host rather than guest-written images.
- LLM prompt injection is possible through PR text, XAML, screenshots, and supporting files. The
  reviewer prompt and contract explicitly treat those inputs as untrusted data.
- `pull_request` workflows can start from a PR-provided definition. The final gate checks trusted
  default-branch scripts, while CODEOWNERS plus a ruleset must protect the workflow definition and
  require the trusted result.
- A compromised Hyper-V host can falsify host-local facts. Keep the Hyper-V host physically and
  administratively separate from general development workstations.

## Interactive worker permissions

The optional interactive worker invokes Copilot CLI with `-p`. Copilot CLI matches shell
`--allow-tool` rules by command name, so verb-scoped rules such as `shell(winapp run:*)`,
`shell(winapp ui inspect:*)`, and `shell(winapp ui screenshot:*)` match no command. The interactive
worker has no WinApp shell access under `-p`; do not broaden its permission boundary to
`shell(winapp:*)`. Native UI evidence remains limited to the protected Hyper-V capture path.

## Local validation

With PowerShell 7, Pester 5.7.1+, and PSScriptAnalyzer:

```powershell
Import-Module Pester -MinimumVersion 5.7.1
Invoke-Pester tests/ci -CI

Get-ChildItem .github/hooks/scripts/ux-audit-*.ps1 |
  Where-Object Name -Match 'prepare-review|capture-files|run-reviewer|signoff' |
  ForEach-Object { Invoke-ScriptAnalyzer -Path $_.FullName -Severity Warning,Error }
actionlint .github/workflows/ux-designer-review.yml
```

The local sign-off tests use a bare Git fixture and synthetic ZIPs; they do not start a VM.

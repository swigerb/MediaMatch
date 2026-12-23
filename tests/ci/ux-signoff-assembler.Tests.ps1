Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'ux-audit-signoff-assembler end to end' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:PrepareScript = Join-Path $script:RepoRoot `
            '.github/hooks/scripts/ux-audit-prepare-review.ps1'
        $script:ReviewerScript = Join-Path $script:RepoRoot `
            '.github/hooks/scripts/ux-audit-run-reviewer.ps1'
        $script:AssemblerScript = Join-Path $script:RepoRoot `
            '.github/hooks/scripts/ux-audit-assemble-signoff.ps1'
        $script:VerifierScript = Join-Path $script:RepoRoot `
            '.github/hooks/scripts/ux-audit-verify-signoff.ps1'
        $script:SchemaPath = Join-Path $script:RepoRoot `
            '.github/schemas/ux-designer-signoff.schema.json'
        $script:ContractPath = Join-Path $script:RepoRoot `
            '.github/agents/ux-designer-reviewer.agent.md'
        $script:OriginalPath = $env:PATH
        $script:OriginalToken = $env:COPILOT_GITHUB_TOKEN
        $script:OriginalResponse = $env:FAKE_COPILOT_RESPONSE
        . $script:VerifierScript

        # A PR diverged from its base: only the PR side of the merge base belongs in the review.
        $PSNativeCommandUseErrorActionPreference = $true
        $script:Origin = Join-Path $TestDrive 'origin.git'
        git init --quiet --bare $script:Origin
        $repo = "--git-dir=$script:Origin"
        git $repo config user.name 'UX fixture'
        git $repo config user.email 'fixture@example.invalid'
        $old = 'removed view' | git $repo hash-object -w --stdin
        $new = 'new PR view' | git $repo hash-object -w --stdin
        $commonTree = "100644 blob $old`tOld.xaml" | git $repo mktree
        $common = git $repo commit-tree $commonTree -m common
        $baseTree = "100644 blob $old`tBaseOnly.txt" | git $repo mktree
        $script:Base = git $repo commit-tree $baseTree -p $common -m base
        $prTree = "100644 blob $new`tView.xaml`n100644 blob $new`tREADME.md" |
            git $repo mktree
        $script:Head = git $repo commit-tree $prTree -p $common -m head
        git $repo update-ref refs/heads/base $script:Base
        git $repo update-ref refs/pull/96/head $script:Head

        function New-UxAssemblerFixture {
            [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
                'PSUseShouldProcessForStateChangingFunctions', '',
                Justification = 'State changes are confined to the Pester TestDrive fixture.')]
            param()
            $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
            $evidence = Join-Path $root 'vm'
            $attestationRoot = Join-Path $root 'attestation'
            $bundle = Join-Path $root 'bundle'
            $fakeBin = Join-Path $root 'bin'
            New-Item -ItemType Directory -Force -Path `
                $evidence, $attestationRoot, $bundle, $fakeBin | Out-Null
            foreach ($theme in @('Light', 'Dark')) {
                $themeRoot = Join-Path $evidence $theme
                New-Item -ItemType Directory -Force -Path $themeRoot | Out-Null
                foreach ($dimension in @('default', 'minimum', 'maximized')) {
                    [byte[]](1, 2, 3) | Set-Content `
                        -LiteralPath (Join-Path $themeRoot "$dimension.png") -AsByteStream
                    $inspectName = if ($dimension -eq 'default') {
                        'inspect.json'
                    } else {
                        "$dimension-inspect.json"
                    }
                    '{"windows":[{"elements":[]}]}' |
                        Set-Content -LiteralPath (Join-Path $themeRoot $inspectName)
                }
            }

            $captures = foreach ($theme in @('Light', 'Dark')) {
                foreach ($dimension in @('default', 'minimum', 'maximized')) {
                    [ordered]@{
                        theme = $theme
                        dimension = $dimension
                        status = 'CAPTURED'
                        inspect = "$theme/$dimension-inspect.json"
                        screenshot = "$theme/$dimension.png"
                    }
                }

            }
            [ordered]@{
                schemaVersion = 1
                verdict = 'NOT_SIGNED_OFF'
                blockedChecks = @()
                captures = @($captures)
            } | ConvertTo-Json -Depth 8 |
                Set-Content -LiteralPath (Join-Path $evidence 'result.json') -Encoding utf8
            'forged VM diff' |
                Set-Content -LiteralPath (Join-Path $evidence 'complete-diff.txt') -Encoding utf8
            'unexpected VM file' | Set-Content -LiteralPath (Join-Path $evidence 'decoy.txt')
            '{"verdict":"SIGNED_OFF","files":[],"findings":[]}' |
                Set-Content -LiteralPath (Join-Path $evidence 'static-result.json') -Encoding utf8

            $attestation = [ordered]@{
                schemaVersion = 1
                repository = 'swigerb/MediaMatch'
                pr_number = 96
                head_sha = $script:Head
                run_id = 101
                os = [ordered]@{
                    caption = 'Microsoft Windows 11 Pro'
                    product_type = 1
                    build_number = 26100
                }
                session = [ordered]@{
                    interactive = $true
                    id = 1
                    explorer_present = $true
                }
                target = [ordered]@{
                    disposable = $true
                    isolation_mode = 'hyperv-checkpoint-ephemeral'
                }
            }
            $attestation | ConvertTo-Json -Depth 8 |
                Set-Content -LiteralPath (
                    Join-Path $attestationRoot 'target-attestation.json') -Encoding utf8
            $prepare = @{
                RepositoryUrl = $script:Origin
                PrNumber = 96
                BaseSha = $script:Base
                HeadSha = $script:Head
                EvidenceArchive = Join-Path $root 'evidence.zip'
                AttestationArchive = Join-Path $root 'attestation.zip'
                ReviewRoot = Join-Path $root 'review-input'
            }
            [IO.Compression.ZipFile]::CreateFromDirectory($evidence, $prepare.EvidenceArchive)
            [IO.Compression.ZipFile]::CreateFromDirectory($attestationRoot, $prepare.AttestationArchive)
            @'
@echo off
pwsh -NoProfile -NonInteractive -Command "[Console]::Out.Write([Environment]::GetEnvironmentVariable('FAKE_COPILOT_RESPONSE'))"
exit /b %ERRORLEVEL%
'@ | Set-Content -LiteralPath (Join-Path $fakeBin 'copilot.cmd') -Encoding ascii

            [pscustomobject][ordered]@{
                root = $root
                prepare = $prepare
                evidence = $prepare.ReviewRoot
                attestationRoot = $attestationRoot
                attestationPath = Join-Path $prepare.ReviewRoot 'target-attestation.json'
                bundle = $bundle
                fakeCopilot = Join-Path $fakeBin 'copilot.cmd'
                reviewerOutput = Join-Path $root 'reviewer-output.json'
                staticResult = Join-Path $evidence 'static-result.json'
            }
        }

        function Invoke-UxAssemblerPipeline {
            [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
                'PSUseShouldProcessForStateChangingFunctions', '',
                Justification = 'State changes are confined to the Pester TestDrive fixture.')]
            param([Parameter(Mandatory)][object]$Review, [switch]$ReplaceReviewedDiff)
            $fixture = New-UxAssemblerFixture
            $prepare = $fixture.prepare
            $diffHash = & $script:PrepareScript @prepare
            $env:PATH = "$(Split-Path -Parent $fixture.fakeCopilot);$script:OriginalPath"
            $env:COPILOT_GITHUB_TOKEN = 'test-token'
            $env:FAKE_COPILOT_RESPONSE = $Review | ConvertTo-Json -Depth 10 -Compress
            & $script:ReviewerScript `
                -TrustedRoot $script:RepoRoot `
                -ArtifactRoot $fixture.evidence `
                -DiffPath (Join-Path $fixture.evidence 'complete-diff.txt') `
                -DiffSha256 $diffHash `
                -CaptureResult (Join-Path $fixture.evidence 'result.json') `
                -OutputJson $fixture.reviewerOutput `
                -CopilotPath $fixture.fakeCopilot
            $reviewer = Get-Content -LiteralPath $fixture.reviewerOutput -Raw |
                ConvertFrom-Json -ErrorAction Stop
            if ($ReplaceReviewedDiff) {
                'changed after review' |
                    Set-Content -LiteralPath (Join-Path $fixture.evidence 'complete-diff.txt')
            }
            $assembledVerdict = & $script:AssemblerScript `
                -Repository 'swigerb/MediaMatch' `
                -PrNumber 96 `
                -BaseSha $script:Base -HeadSha $script:Head -DiffSha256 $diffHash `
                -RunId 101 `
                -RunUrl 'https://github.com/swigerb/MediaMatch/actions/runs/101' `
                -EvidenceRoot $fixture.evidence `
                -ReviewerOutput $fixture.reviewerOutput `
                -AttestationPath $fixture.attestationPath `
                -EvidenceArtifactId 11 `
                -EvidenceArtifactDigest ('a' * 64) `
                -AttestationArtifactId 12 `
                -AttestationArtifactDigest ('b' * 64) `
                -ContractPath $script:ContractPath `
                -SchemaPath $script:SchemaPath `
                -OutputBundle $fixture.bundle
            $signoff = Get-Content -LiteralPath (Join-Path $fixture.bundle 'ux-signoff.json') -Raw |
                ConvertFrom-Json -ErrorAction Stop
            [pscustomobject][ordered]@{
                fixture = $fixture
                reviewer = $reviewer
                assembledVerdict = [string]$assembledVerdict
                signoff = $signoff
            }
        }

        function Invoke-UxFixtureVerification {
            param([Parameter(Mandatory)]$Fixture)
            $script:AssemblerFixture = $Fixture
            $candidate = [pscustomobject][ordered]@{
                artifact = [pscustomobject][ordered]@{
                    id = 11
                    expired = $false
                    created_at = '2026-12-14T12:00:00Z'
                }
                run = [pscustomobject][ordered]@{
                    id = 101
                    conclusion = 'success'
                    display_title = "PR #96 @ $script:Head"
                }
                provenance = [pscustomobject][ordered]@{
                    path = '.github/workflows/ux-designer-review.yml'
                    event = 'workflow_dispatch'
                    headBranch = 'master'
                    repository = 'swigerb/MediaMatch'
                    headRepository = 'swigerb/MediaMatch'
                    actor = 'maintainer'
                    triggeringActor = 'maintainer'
                    actorPermission = 'admin'
                    triggeringPermission = 'admin'
                    reachableStatus = 'behind'
                }
            }
            Mock Get-UxGitHubEvidence {
                [pscustomobject]@{ candidates = @($candidate); reviewRuns = @() }
            }
            Mock Get-UxAttestationArtifact {
                [pscustomobject]@{ id = 12; expired = $false; workflow_run = @{ id = 101 } }
            }
            Mock Expand-UxArtifactBundle {
                if ([long]$Artifact.id -eq 12) {
                    return $script:AssemblerFixture.fixture.attestationRoot
                }
                return $script:AssemblerFixture.fixture.bundle
            }
            Invoke-UxSignoffVerification `
                -Repository 'swigerb/MediaMatch' `
                -PrNumber 96 `
                -HeadSha $script:Head `
                -StaticResult $script:AssemblerFixture.fixture.staticResult `
                -SchemaPath $script:SchemaPath `
                -ContractPath $script:ContractPath `
                -DefaultBranch 'master'
        }
        $script:Approval = @{
            schemaVersion = 1
            verdict = 'SIGNED_OFF'
            scope = 'windows-preview'
            deterministic = @{ verdict = 'SIGNED_OFF'; findings = @() }
            reviewer = @{ verdict = 'SIGNED_OFF'; findings = @(); blockedChecks = @() }
        }
    }

    AfterEach {
        $env:PATH = $script:OriginalPath
        $env:COPILOT_GITHUB_TOKEN = $script:OriginalToken
        $env:FAKE_COPILOT_RESPONSE = $script:OriginalResponse
    }

    It 'reviews and manifests the pinned three-dot diff, never the VM copy or other VM files' {
        $pipeline = Invoke-UxAssemblerPipeline -Review $script:Approval
        $fixture = $pipeline.fixture
        $path = Join-Path $fixture.evidence 'complete-diff.txt'
        $diff = Get-Content -LiteralPath $path -Raw
        $diff | Should -Match 'View\.xaml'
        $diff | Should -Match '\+new PR view'
        $diff | Should -Match 'README\.md'
        $diff | Should -Match 'Old\.xaml'
        $diff | Should -Match '-removed view'
        $diff | Should -Not -Match 'BaseOnly|forged VM diff'
        Test-Path -LiteralPath (Join-Path $fixture.evidence 'decoy.txt') | Should -BeFalse
        Test-Path -LiteralPath (Join-Path $fixture.evidence 'View.xaml') | Should -BeFalse
        $manifest = Get-Content -LiteralPath (Join-Path $fixture.bundle 'manifest.json') -Raw |
            ConvertFrom-Json
        $manifest.review_diff.base_sha | Should -BeExactly $script:Base
        $manifest.review_diff.head_sha | Should -BeExactly $script:Head
        $manifest.review_diff.sha256 | Should -Be (Get-FileHash -LiteralPath $path).Hash
        ($manifest.files | Where-Object path -eq 'complete-diff.txt').sha256 |
            Should -Be $manifest.review_diff.sha256
        (Invoke-UxFixtureVerification -Fixture $pipeline).code | Should -Be 'SIGNED_OFF'
    }

    It 'blocks a PR ref that moved after authorization instead of using the VM diff' {
        $prepare = (New-UxAssemblerFixture).prepare
        $prepare.HeadSha = $script:Base
        { & $script:PrepareScript @prepare } | Should -Throw '*authorized base_sha or head_sha*'
        Test-Path -LiteralPath (Join-Path $prepare.ReviewRoot 'complete-diff.txt') | Should -BeFalse
    }

    It 'rejects an empty Git diff even with a non-empty VM diff' {
        $prepare = (New-UxAssemblerFixture).prepare
        $prepare.BaseSha = $script:Head
        { & $script:PrepareScript @prepare } | Should -Throw '*diff is empty*'
    }

    It 'blocks <Problem> capture data before review' -ForEach @(
        @{ Problem = 'missing' }
        @{ Problem = 'duplicate' }
    ) {
        $prepare = (New-UxAssemblerFixture).prepare
        $archive = [IO.Compression.ZipFile]::Open($prepare.EvidenceArchive, 'Update')
        try {
            if ($Problem -eq 'missing') {
                $archive.GetEntry('Light/inspect.json').Delete()
            } else {
                $archive.CreateEntry('Light/inspect.json') | Out-Null
            }
        } finally {
            $archive.Dispose()
        }
        { & $script:PrepareScript @prepare } | Should -Throw '*exactly one*Light/inspect.json*'
    }

    It 'rejects a diff replaced between reviewer invocation and assembly' {
        { Invoke-UxAssemblerPipeline -Review $script:Approval -ReplaceReviewedDiff } |
            Should -Throw '*clean review diff changed*'
    }

    It 'does not sign off SIGNED_OFF when a blocker finding exists' {
        $pipeline = Invoke-UxAssemblerPipeline -Review ([ordered]@{
            schemaVersion = 1
            verdict = 'SIGNED_OFF'
            scope = 'windows-preview'
            deterministic = [ordered]@{
                verdict = 'NOT_SIGNED_OFF'
                findings = @([ordered]@{ severity = 'blocker'; rule = 'test-blocker' })
            }
            reviewer = [ordered]@{
                verdict = 'SIGNED_OFF'
                findings = @()
                blockedChecks = @()
            }
        })

        $pipeline.reviewer.verdict | Should -Be 'NOT_SIGNED_OFF'
        $pipeline.reviewer.rawVerdict | Should -Be 'SIGNED_OFF'
        $pipeline.assembledVerdict | Should -Be 'REJECTED'
        $pipeline.signoff.review.verdict | Should -Be 'REJECTED'
        (Invoke-UxFixtureVerification -Fixture $pipeline).code |
            Should -Be 'REVIEWER_REJECTED'
    }

    It 'does not sign off SIGNED_OFF when the reviewer scope is uno-skia' {
        $pipeline = Invoke-UxAssemblerPipeline -Review ([ordered]@{
            schemaVersion = 1
            verdict = 'SIGNED_OFF'
            scope = 'uno-skia'
            deterministic = [ordered]@{ verdict = 'SIGNED_OFF'; findings = @() }
            reviewer = [ordered]@{
                verdict = 'SIGNED_OFF'
                findings = @()
                blockedChecks = @()
            }
        })

        $pipeline.reviewer.verdict | Should -Be 'BLOCKED'
        $pipeline.assembledVerdict | Should -Be 'BLOCKED'
        $pipeline.signoff.review.verdict | Should -Be 'BLOCKED'
        (Invoke-UxFixtureVerification -Fixture $pipeline).code | Should -Be 'NOT_SIGNED_OFF'
    }

    It 'does not sign off SIGNED_OFF when top-level and reviewer verdicts disagree' {
        $pipeline = Invoke-UxAssemblerPipeline -Review ([ordered]@{
            schemaVersion = 1
            verdict = 'SIGNED_OFF'
            scope = 'windows-preview'
            deterministic = [ordered]@{ verdict = 'SIGNED_OFF'; findings = @() }
            reviewer = [ordered]@{
                verdict = 'NOT_SIGNED_OFF'
                findings = @()
                blockedChecks = @()
            }
        })

        $pipeline.reviewer.verdict | Should -Be 'BLOCKED'
        $pipeline.assembledVerdict | Should -Be 'BLOCKED'
        $pipeline.signoff.review.verdict | Should -Be 'BLOCKED'
        (Invoke-UxFixtureVerification -Fixture $pipeline).code | Should -Be 'NOT_SIGNED_OFF'
    }
}

Describe 'ux-designer-review trust boundary' {
    BeforeAll {
        $script:TrustRepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:Workflow = Get-Content -LiteralPath (Join-Path $script:TrustRepoRoot `
            '.github/workflows/ux-designer-review.yml') -Raw
        $script:Orchestrator = Get-Content -LiteralPath (Join-Path $script:TrustRepoRoot `
            'infra/ux-runner/hyperv/Invoke-HyperVUxReview.ps1') -Raw
    }

    It 'keeps reviewer execution and secrets out of the VM capture job' {
        $captureStart = $script:Workflow.IndexOf("  capture:", [StringComparison]::Ordinal)
        $signoffStart = $script:Workflow.IndexOf("  signoff:", [StringComparison]::Ordinal)
        $capture = $script:Workflow.Substring($captureStart, $signoffStart - $captureStart)
        $signoff = $script:Workflow.Substring($signoffStart)

        $capture | Should -Not -Match 'COPILOT_REVIEWER_TOKEN'
        $capture | Should -Not -Match 'GH_TOKEN|secrets\.|complete-diff\.txt'
        $capture | Should -Match 'permissions:\s+contents: read\s+defaults:'
        $capture | Should -Not -Match 'ux-audit-run-reviewer\.ps1'
        $capture | Should -Not -Match 'ux-audit-assemble-signoff\.ps1'
        $capture | Should -Match 'Upload untrusted VM evidence'
        $capture | Should -Match 'pwsh -NoProfile -NonInteractive'
        $capture | Should -Match "\[Environment\]::GetEnvironmentVariable\('Path', 'Machine'\)"
        $signoff | Should -Match 'environment: ux-designer-review-token'
        $signoff | Should -Match 'COPILOT_REVIEWER_TOKEN'
    }

    It 'uses the authorized Git revisions and the same clean input and digest at review and assembly' {
        $signoff = ($script:Workflow -split '(?m)^  signoff:')[1] -split '(?m)^  report:' |
            Select-Object -First 1
        $signoff | Should -Not -Match 'untrusted-vm-evidence|Expand-Archive|pr_under_test'
        $steps = $signoff -split '(?m)^      - name: '
        $prepare = $steps | Where-Object { $_ -match 'id: prepare\b' }
        $prepare | Should -Match 'BASE_SHA: \$\{\{ needs\.authorize\.outputs\.base_sha \}\}'
        $prepare | Should -Match 'HEAD_SHA: \$\{\{ needs\.authorize\.outputs\.head_sha \}\}'
        $prepare | Should -Match '_trusted_gate/.github/hooks/scripts/ux-audit-prepare-review\.ps1'
        $prepare | Should -Match '-RepositoryUrl "\$env:GITHUB_SERVER_URL/\$env:GITHUB_REPOSITORY\.git"'
        $prepare | Should -Match '-BaseSha \$env:BASE_SHA -HeadSha \$env:HEAD_SHA'
        $prepare | Should -Match '-ReviewRoot review-input'
        $prepare | Should -Not -Match 'continue-on-error|COPILOT_REVIEWER_TOKEN'
        $reviewer = $steps | Where-Object { $_ -match 'id: reviewer\b' }
        $assemble = $steps | Where-Object { $_ -match 'id: assemble\b' }
        $reviewer | Should -Match '-DiffPath \(Resolve-Path review-input/complete-diff\.txt\)'
        $reviewer | Should -Match '-ArtifactRoot \(Resolve-Path review-input\)'
        $assemble | Should -Match '-EvidenceRoot \(Resolve-Path review-input\)'
        foreach ($step in @($reviewer, $assemble)) {
            $step | Should -Match 'DIFF_SHA256: \$\{\{ steps\.prepare\.outputs\.diff_sha256 \}\}'
            $step | Should -Match '-DiffSha256 \$env:DIFF_SHA256'
        }
    }

    It 'documents the shared guest identity and VM-asserted evidence limits' {
        $docs = Get-Content -LiteralPath (Join-Path $script:TrustRepoRoot 'docs/ux-review-gate.md') -Raw
        $risks = ($docs -split '## Residual risks')[1] -split '\r?\n## ' | Select-Object -First 1
        $risks | Should -Match 'share the `uxrunner` guest account'
        $risks | Should -Match 'runtime token'
        $risks | Should -Match 'separate low-privilege build account is \*\*not provisioned\*\*'
        $risks | Should -Match '`result\.json` capture statuses, screenshots and UIA output'
    }

    It 'digest-binds VM evidence before reviewer execution on the clean runner' {
        $digestStep = $script:Workflow.IndexOf(
            'Download and digest VM artifacts',
            [StringComparison]::Ordinal)
        $reviewerStep = $script:Workflow.IndexOf(
            'Run independent UX designer reviewer',
            [StringComparison]::Ordinal)

        $digestStep | Should -BeGreaterThan 0
        $reviewerStep | Should -BeGreaterThan $digestStep
        $script:Workflow.Substring($digestStep, $reviewerStep - $digestStep) |
            Should -Match 'Get-FileHash.*Algorithm SHA256'
        $script:Workflow.Substring($digestStep, $reviewerStep - $digestStep) |
            Should -Match 'VM .* artifact digest mismatch'
    }

    It 'requires one strict per-run runner label and checks all queued states' {
        $script:Workflow | Should -Match 'runner_label'
        $script:Workflow | Should -Match '\^ux-\[0-9a-f\]\{32\}\$'
        $script:Orchestrator | Should -Match 'queued.*waiting.*pending.*requested'
        $script:Orchestrator | Should -Match 'hyperv-ephemeral.*\$runnerLabel'
    }
}

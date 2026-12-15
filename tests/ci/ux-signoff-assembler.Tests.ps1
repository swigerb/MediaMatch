Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'ux-audit-signoff-assembler end to end' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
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

        function New-UxAssemblerFixture {
            [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
                'PSUseShouldProcessForStateChangingFunctions', '',
                Justification = 'State changes are confined to the Pester TestDrive fixture.')]
            param()
            $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
            $evidence = Join-Path $root 'evidence'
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
            'precomputed complete diff' |
                Set-Content -LiteralPath (Join-Path $evidence 'complete-diff.txt') -Encoding utf8
            '{"verdict":"SIGNED_OFF","files":[],"findings":[]}' |
                Set-Content -LiteralPath (Join-Path $evidence 'static-result.json') -Encoding utf8

            $attestation = [ordered]@{
                schemaVersion = 1
                repository = 'swigerb/MediaMatch'
                pr_number = 96
                head_sha = ('a' * 40)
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
            @'
@echo off
pwsh -NoProfile -NonInteractive -Command "[Console]::Out.Write([Environment]::GetEnvironmentVariable('FAKE_COPILOT_RESPONSE'))"
exit /b %ERRORLEVEL%
'@ | Set-Content -LiteralPath (Join-Path $fakeBin 'copilot.cmd') -Encoding ascii

            [pscustomobject][ordered]@{
                root = $root
                evidence = $evidence
                attestationRoot = $attestationRoot
                attestationPath = Join-Path $attestationRoot 'target-attestation.json'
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
            param([Parameter(Mandatory)][object]$Review)
            $fixture = New-UxAssemblerFixture
            $env:PATH = "$(Split-Path -Parent $fixture.fakeCopilot);$script:OriginalPath"
            $env:COPILOT_GITHUB_TOKEN = 'test-token'
            $env:FAKE_COPILOT_RESPONSE = $Review | ConvertTo-Json -Depth 10 -Compress
            & $script:ReviewerScript `
                -TrustedRoot $script:RepoRoot `
                -PrRoot $fixture.evidence `
                -ArtifactRoot $fixture.evidence `
                -DiffPath (Join-Path $fixture.evidence 'complete-diff.txt') `
                -CaptureResult (Join-Path $fixture.evidence 'result.json') `
                -OutputJson $fixture.reviewerOutput `
                -CopilotPath $fixture.fakeCopilot
            $reviewer = Get-Content -LiteralPath $fixture.reviewerOutput -Raw |
                ConvertFrom-Json -ErrorAction Stop
            $assembledVerdict = & $script:AssemblerScript `
                -Repository 'swigerb/MediaMatch' `
                -PrNumber 96 `
                -HeadSha ('a' * 40) `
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
                    display_title = "PR #96 @ $('a' * 40)"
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
                -HeadSha ('a' * 40) `
                -StaticResult $script:AssemblerFixture.fixture.staticResult `
                -SchemaPath $script:SchemaPath `
                -ContractPath $script:ContractPath `
                -DefaultBranch 'master'
        }
    }

    AfterEach {
        $env:PATH = $script:OriginalPath
        $env:COPILOT_GITHUB_TOKEN = $script:OriginalToken
        $env:FAKE_COPILOT_RESPONSE = $script:OriginalResponse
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
        $capture | Should -Not -Match 'ux-audit-run-reviewer\.ps1'
        $capture | Should -Not -Match 'ux-audit-assemble-signoff\.ps1'
        $capture | Should -Match 'Upload untrusted VM evidence'
        $capture | Should -Match 'pwsh -NoProfile -NonInteractive'
        $capture | Should -Match "\[Environment\]::GetEnvironmentVariable\('Path', 'Machine'\)"
        $signoff | Should -Match 'environment: ux-designer-review-token'
        $signoff | Should -Match 'COPILOT_REVIEWER_TOKEN'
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

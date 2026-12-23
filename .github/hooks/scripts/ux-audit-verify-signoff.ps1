[Diagnostics.CodeAnalysis.SuppressMessageAttribute(
    'PSReviewUnusedParameter', '',
    Justification = 'Top-level parameters are consumed by Invoke-UxVerifierMain after dot-source-safe definitions.')]
[CmdletBinding()]
param(
    [string]$Repository,
    [int]$PrNumber,
    [string]$HeadSha,
    [string]$StaticResult,
    [string]$SchemaPath,
    [string]$ContractPath,
    [string]$DefaultBranch,
    [string]$ArtifactDirectory,
    [string]$OutputJson,
    [string]$SummaryPath = $env:GITHUB_STEP_SUMMARY
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-UxObjectProperty {
    param([AllowNull()]$InputObject, [Parameter(Mandatory)][string]$Name)
    if ($null -eq $InputObject) { return $null }
    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Invoke-UxGitHubApi {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][string]$Endpoint,
        [ValidateSet('GET', 'POST')][string]$Method = 'GET'
    )
    $arguments = @('api', '--method', $Method, "repos/$Repository/$($Endpoint.TrimStart('/'))")
    $output = @(& gh @arguments 2>&1)
    if ($LASTEXITCODE -ne 0) {
        throw "GitHub API $Method $Endpoint failed with exit ${LASTEXITCODE}: $($output -join "`n")"
    }
    $json = $output -join "`n"
    if ([string]::IsNullOrWhiteSpace($json)) { return $null }
    try {
        return $json | ConvertFrom-Json -ErrorAction Stop
    } catch {
        throw "GitHub API $Method $Endpoint returned invalid JSON: $($_.Exception.Message)"
    }
}

function Save-UxGitHubArtifact {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][long]$ArtifactId,
        [Parameter(Mandatory)][string]$Destination
    )
    $directory = Split-Path -Parent $Destination
    if ($directory) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
    & gh api --method GET "repos/$Repository/actions/artifacts/$ArtifactId/zip" --output $Destination
    if ($LASTEXITCODE -ne 0) { throw "Artifact $ArtifactId download failed with exit $LASTEXITCODE." }
    if (-not (Test-Path -LiteralPath $Destination -PathType Leaf) -or
        (Get-Item -LiteralPath $Destination).Length -eq 0) {
        throw "Artifact $ArtifactId download produced no archive."
    }
}

function Expand-UxArtifactBundle {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)]$Artifact,
        [Parameter(Mandatory)][string]$Root
    )
    $artifactId = [long](Get-UxObjectProperty $Artifact 'id')
    $bundleRoot = Join-Path $Root "artifact-$artifactId"
    $archive = "$bundleRoot.zip"
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    Save-UxGitHubArtifact -Repository $Repository -ArtifactId $artifactId -Destination $archive
    Expand-Archive -LiteralPath $archive -DestinationPath $bundleRoot -Force
    return $bundleRoot
}

function Get-UxRunProvenance {
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)]$Run,
        [Parameter(Mandatory)][string]$DefaultBranch
    )
    $path = [string](Get-UxObjectProperty $Run 'path')
    $path = [regex]::Replace($path, '@[^@]+$', '')
    $runRepository = [string](Get-UxObjectProperty (Get-UxObjectProperty $Run 'repository') 'full_name')
    $headRepository = [string](Get-UxObjectProperty (Get-UxObjectProperty $Run 'head_repository') 'full_name')
    $actor = [string](Get-UxObjectProperty (Get-UxObjectProperty $Run 'actor') 'login')
    $triggeringActor = [string](Get-UxObjectProperty (Get-UxObjectProperty $Run 'triggering_actor') 'login')
    if ([string]::IsNullOrWhiteSpace($triggeringActor)) { $triggeringActor = $actor }

    $actorPermission = (Invoke-UxGitHubApi -Repository $Repository `
        -Endpoint "collaborators/$actor/permission").role_name
    $triggeringPermission = if ($triggeringActor -eq $actor) {
        $actorPermission
    } else {
        (Invoke-UxGitHubApi -Repository $Repository `
            -Endpoint "collaborators/$triggeringActor/permission").role_name
    }
    $runSha = [string](Get-UxObjectProperty $Run 'head_sha')
    $comparison = if ([string]::IsNullOrWhiteSpace($runSha)) {
        $null
    } else {
        Invoke-UxGitHubApi -Repository $Repository `
            -Endpoint "compare/$DefaultBranch...$runSha"
    }

    [pscustomobject][ordered]@{
        path = $path
        event = [string](Get-UxObjectProperty $Run 'event')
        headBranch = [string](Get-UxObjectProperty $Run 'head_branch')
        repository = $runRepository
        headRepository = $headRepository
        actor = $actor
        triggeringActor = $triggeringActor
        actorPermission = [string]$actorPermission
        triggeringPermission = [string]$triggeringPermission
        reachableStatus = [string](Get-UxObjectProperty $comparison 'status')
    }
}

function Get-UxGitHubEvidence {
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][int]$PrNumber,
        [Parameter(Mandatory)][string]$HeadSha,
        [Parameter(Mandatory)][string]$DefaultBranch
    )
    $artifactName = "ux-designer-signoff-$HeadSha"
    $artifactSearch = Invoke-UxGitHubApi -Repository $Repository `
        -Endpoint "actions/artifacts?name=$artifactName&per_page=100"
    $candidates = [Collections.Generic.List[object]]::new()
    foreach ($artifact in @(Get-UxObjectProperty $artifactSearch 'artifacts')) {
        $runId = [long](Get-UxObjectProperty (Get-UxObjectProperty $artifact 'workflow_run') 'id')
        if ($runId -le 0) { continue }
        $run = Invoke-UxGitHubApi -Repository $Repository -Endpoint "actions/runs/$runId"
        $provenance = Get-UxRunProvenance -Repository $Repository -Run $run `
            -DefaultBranch $DefaultBranch
        $candidates.Add([pscustomobject][ordered]@{
            artifact = $artifact
            run = $run
            provenance = $provenance
        })
    }

    $runSearch = Invoke-UxGitHubApi -Repository $Repository `
        -Endpoint "actions/workflows/ux-designer-review.yml/runs?branch=$DefaultBranch&event=workflow_dispatch&per_page=100"
    $reviewRuns = [Collections.Generic.List[object]]::new()
    $matchingRuns = @(
        (Get-UxObjectProperty $runSearch 'workflow_runs') | Where-Object {
            $displayTitle = [string](Get-UxObjectProperty $_ 'display_title')
            (Get-UxObjectProperty $_ 'status') -eq 'completed' -and
                $displayTitle -match "(?i)^PR #$PrNumber @ [0-9a-f]{40}(?: \[[0-9a-f-]{36}\])?$"
        }
    )
    $exactRuns = @(
        $matchingRuns | Where-Object {
            [string](Get-UxObjectProperty $_ 'display_title') -match
                "(?i)^PR #$PrNumber @ $HeadSha(?: \[[0-9a-f-]{36}\])?$"
        }
    )
    foreach ($run in $exactRuns) {
        $provenance = Get-UxRunProvenance -Repository $Repository -Run $run `
            -DefaultBranch $DefaultBranch
        $reviewRuns.Add([pscustomobject][ordered]@{
            run = $run
            provenance = $provenance
        })
    }
    if ($candidates.Count -eq 0 -and $exactRuns.Count -eq 0) {
        foreach ($run in ($matchingRuns | Sort-Object created_at -Descending)) {
            $provenance = Get-UxRunProvenance -Repository $Repository -Run $run `
                -DefaultBranch $DefaultBranch
            $candidate = [pscustomobject][ordered]@{
                run = $run
                provenance = $provenance
            }
            if (@(Test-UxRunProvenance -Candidate $candidate `
                    -Repository $Repository -DefaultBranch $DefaultBranch).Count -eq 0) {
                $reviewRuns.Add($candidate)
                break
            }
        }
    }
    [pscustomobject][ordered]@{
        candidates = @($candidates)
        reviewRuns = @($reviewRuns)
    }
}

function Test-UxRunProvenance {
    param(
        [Parameter(Mandatory)]$Candidate,
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][string]$DefaultBranch
    )
    $provenance = Get-UxObjectProperty $Candidate 'provenance'
    $allowedPermissions = @('admin', 'maintain', 'write')
    $errors = [Collections.Generic.List[string]]::new()
    if ((Get-UxObjectProperty $provenance 'path') -ne '.github/workflows/ux-designer-review.yml') {
        $errors.Add("workflow path is '$($provenance.path)'")
    }
    if ((Get-UxObjectProperty $provenance 'headBranch') -ne $DefaultBranch) {
        $errors.Add("head_branch is '$($provenance.headBranch)'")
    }
    if ((Get-UxObjectProperty $provenance 'event') -ne 'workflow_dispatch') {
        $errors.Add("event is '$($provenance.event)'")
    }
    if ((Get-UxObjectProperty $provenance 'repository') -ne $Repository -or
        (Get-UxObjectProperty $provenance 'headRepository') -ne $Repository) {
        $errors.Add('run repository or head repository does not match')
    }
    if ((Get-UxObjectProperty $provenance 'reachableStatus') -notin @('identical', 'behind')) {
        $errors.Add("run head is not reachable from '$DefaultBranch'")
    }
    if ((Get-UxObjectProperty $provenance 'actorPermission') -notin $allowedPermissions) {
        $errors.Add("actor '$($provenance.actor)' lacks admin, maintain, or write permission")
    }
    if ((Get-UxObjectProperty $provenance 'triggeringPermission') -notin $allowedPermissions) {
        $errors.Add("triggering actor '$($provenance.triggeringActor)' lacks admin, maintain, or write permission")
    }
    return @($errors)
}

function Get-UxAttestationArtifact {
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][string]$HeadSha,
        [Parameter(Mandatory)][long]$RunId
    )
    $search = Invoke-UxGitHubApi -Repository $Repository `
        -Endpoint "actions/artifacts?name=ux-designer-attestation-$HeadSha&per_page=100"
    $artifactMatches = @(
        (Get-UxObjectProperty $search 'artifacts') | Where-Object {
            [long](Get-UxObjectProperty (Get-UxObjectProperty $_ 'workflow_run') 'id') -eq $RunId -and
            (Get-UxObjectProperty $_ 'expired') -ne $true
        } | Sort-Object created_at -Descending
    )
    return $artifactMatches | Select-Object -First 1
}

function Test-UxJsonSchema {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$SchemaPath
    )
    Test-Json -Path $Path -SchemaFile $SchemaPath -ErrorAction Stop | Out-Null
}

function Get-UxRelativePath {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Path)
    if ([IO.Path]::IsPathRooted($Path) -or $Path -match '(^|[\\/])\.\.([\\/]|$)') {
        throw "Artifact path is absolute or traverses a parent: $Path"
    }
    $fullRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $fullPath = [IO.Path]::GetFullPath((Join-Path $Root $Path))
    $prefix = "$fullRoot$([IO.Path]::DirectorySeparatorChar)"
    if (-not $fullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Artifact path is outside the bundle: $Path"
    }
    return $fullPath
}

function Test-UxManifest {
    param(
        [Parameter(Mandatory)][string]$BundleRoot,
        [Parameter(Mandatory)][string]$ManifestPath,
        [Parameter(Mandatory)][string]$HeadSha
    )
    $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json -ErrorAction Stop
    $diff = Get-UxObjectProperty $manifest 'review_diff'
    if ([string](Get-UxObjectProperty $diff 'base_sha') -cnotmatch '\A[0-9a-f]{40}\z' -or
        [string](Get-UxObjectProperty $diff 'head_sha') -cne $HeadSha) {
        throw 'The clean review diff is missing its authorized base or exact head binding.'
    }
    $listed = @(Get-UxObjectProperty $manifest 'files')
    if ($listed.Count -eq 0) { throw 'The artifact manifest contains no files.' }
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $listed) {
        $path = [string](Get-UxObjectProperty $entry 'path')
        $hash = [string](Get-UxObjectProperty $entry 'sha256')
        if ([string]::IsNullOrWhiteSpace($path) -or $hash -notmatch '^[0-9A-Fa-f]{64}$') {
            throw 'Manifest entries require path and a 64-character SHA-256.'
        }
        if (-not $names.Add($path.Replace('\', '/'))) {
            throw "Manifest lists '$path' more than once."
        }
        $fullPath = Get-UxRelativePath -Root $BundleRoot -Path $path
        if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
            throw "Manifest file is missing: $path"
        }
        $actual = (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash
        if ($actual -ne $hash) {
            throw "SHA-256 mismatch for '$path'."
        }
        if ($path -eq 'complete-diff.txt' -and (
                (Get-Item -LiteralPath $fullPath).Length -eq 0 -or
                $actual -ne [string](Get-UxObjectProperty $diff 'sha256'))) {
            throw 'The bundled complete-diff.txt is empty or does not match the clean review digest.'
        }
    }
    if (-not $names.Contains('complete-diff.txt')) {
        throw 'The manifest must include the clean complete-diff.txt.'
    }
    $actualFiles = @(
        Get-ChildItem -LiteralPath $BundleRoot -File -Recurse | ForEach-Object {
            $_.FullName.Substring($BundleRoot.Length).TrimStart('\', '/').Replace('\', '/')
        } | Where-Object { $_ -ne 'manifest.json' }
    )
    $extras = @($actualFiles | Where-Object { -not $names.Contains($_) })
    if ($extras.Count -gt 0) {
        throw "Artifact contains unlisted file(s): $($extras -join ', ')"
    }
    return ,$names
}

function Add-UxVerificationFailure {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][Collections.Generic.List[object]]$Failures,
        [Parameter(Mandatory)][string]$Code,
        [Parameter(Mandatory)][string]$Message
    )
    $Failures.Add([pscustomobject][ordered]@{ code = $Code; message = $Message })
}

function Invoke-UxSignoffVerification {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][int]$PrNumber,
        [Parameter(Mandatory)][string]$HeadSha,
        [Parameter(Mandatory)][string]$StaticResult,
        [Parameter(Mandatory)][string]$SchemaPath,
        [Parameter(Mandatory)][string]$ContractPath,
        [string]$DefaultBranch,
        [string]$ArtifactDirectory
    )

    $failures = [Collections.Generic.List[object]]::new()
    $warnings = [Collections.Generic.List[object]]::new()
    $selectedRunId = $null
    $static = $null
    try {
        $static = Get-Content -LiteralPath $StaticResult -Raw -ErrorAction Stop |
            ConvertFrom-Json -ErrorAction Stop
        $staticVerdict = [string](Get-UxObjectProperty $static 'verdict')
        if ($staticVerdict -notin @('SIGNED_OFF', 'NOT_APPLICABLE')) {
            Add-UxVerificationFailure $failures 'STATIC_BLOCKED' `
                "Trusted deterministic verdict is '$staticVerdict'."
        }
    } catch {
        Add-UxVerificationFailure $failures 'STATIC_BLOCKED' `
            "Trusted deterministic result is unavailable or invalid: $($_.Exception.Message)"
    }

    if ([string]::IsNullOrWhiteSpace($DefaultBranch)) {
        try {
            $DefaultBranch = [string]((Invoke-UxGitHubApi -Repository $Repository `
                -Endpoint '').default_branch)
        } catch {
            Add-UxVerificationFailure $failures 'UNTRUSTED_PROVENANCE' `
                "Default branch could not be resolved: $($_.Exception.Message)"
            $DefaultBranch = 'master'
        }
    }

    $evidence = $null
    try {
        $evidence = Get-UxGitHubEvidence -Repository $Repository -PrNumber $PrNumber `
            -HeadSha $HeadSha -DefaultBranch $DefaultBranch
    } catch {
        Add-UxVerificationFailure $failures 'UNTRUSTED_PROVENANCE' `
            "Trusted evidence discovery failed: $($_.Exception.Message)"
    }

    $selected = $null
    if ($null -ne $evidence) {
        $candidates = @(Get-UxObjectProperty $evidence 'candidates')
        $trustedReviewRuns = [Collections.Generic.List[object]]::new()
        foreach ($reviewRun in @(Get-UxObjectProperty $evidence 'reviewRuns')) {
            if (@(Test-UxRunProvenance -Candidate $reviewRun `
                    -Repository $Repository -DefaultBranch $DefaultBranch).Count -eq 0) {
                $trustedReviewRuns.Add($reviewRun)
            }
        }
        $trustedExactRuns = @(
            $trustedReviewRuns | Where-Object {
                [string](Get-UxObjectProperty (Get-UxObjectProperty $_ 'run') 'display_title') -match
                    "(?i)^PR #$PrNumber @ $HeadSha(?: \[[0-9a-f-]{36}\])?$"
            }
        )
        $trusted = [Collections.Generic.List[object]]::new()
        $untrustedReasons = [Collections.Generic.List[string]]::new()
        foreach ($candidate in $candidates) {
            $reasons = @(Test-UxRunProvenance -Candidate $candidate `
                -Repository $Repository -DefaultBranch $DefaultBranch)
            if ($reasons.Count -eq 0) {
                $trusted.Add($candidate)
            } else {
                $runId = [long](Get-UxObjectProperty (Get-UxObjectProperty $candidate 'run') 'id')
                $untrustedReasons.Add("Run $runId was ignored: $($reasons -join '; ').")
            }
        }
        $selected = $trusted |
            Sort-Object { Get-UxObjectProperty (Get-UxObjectProperty $_ 'artifact') 'created_at' } |
            Select-Object -Last 1

        if ($null -ne $selected -and $trustedExactRuns.Count -gt 0) {
            $latestExactRun = $trustedExactRuns |
                Sort-Object { Get-UxObjectProperty (Get-UxObjectProperty $_ 'run') 'created_at' } |
                Select-Object -Last 1
            $latestExactRunId = [long](Get-UxObjectProperty `
                (Get-UxObjectProperty $latestExactRun 'run') 'id')
            $selectedCandidateRunId = [long](Get-UxObjectProperty `
                (Get-UxObjectProperty $selected 'run') 'id')
            if ($latestExactRunId -ne $selectedCandidateRunId) {
                Add-UxVerificationFailure $failures 'NOT_SIGNED_OFF' `
                    "Latest trusted run $latestExactRunId for head $HeadSha completed without a usable sign-off artifact."
                $selected = $null
            }
        }

        if ($null -eq $selected) {
            if ($candidates.Count -gt 0) {
                if ($untrustedReasons.Count -gt 0) {
                    Add-UxVerificationFailure $failures 'UNTRUSTED_PROVENANCE' `
                        ($untrustedReasons -join ' ')
                }
            } else {
                if ($trustedExactRuns.Count -gt 0) {
                    Add-UxVerificationFailure $failures 'NOT_SIGNED_OFF' `
                        "The latest trusted review run for head $HeadSha did not publish an artifact."
                } elseif ($trustedReviewRuns.Count -gt 0) {
                    Add-UxVerificationFailure $failures 'STALE_EVIDENCE' `
                        "Trusted designer evidence exists for PR #$PrNumber but not for head $HeadSha."
                } else {
                    Add-UxVerificationFailure $failures 'MISSING_SIGNOFF' `
                        "No designer sign-off artifact exists for head $HeadSha."
                }
            }
        } else {
            foreach ($warning in $untrustedReasons) {
                $warnings.Add([pscustomobject][ordered]@{
                    code = 'UNTRUSTED_PROVENANCE'
                    message = $warning
                })
            }
        }
    }

    $signoff = $null
    $bundleRoot = $null
    $attestationRoot = $null
    $artifactHashEntries = $null
    if ($null -ne $selected) {
        $selectedRun = Get-UxObjectProperty $selected 'run'
        $selectedRunId = [long](Get-UxObjectProperty $selectedRun 'id')
        $artifact = Get-UxObjectProperty $selected 'artifact'
        if ((Get-UxObjectProperty $artifact 'expired') -eq $true) {
            Add-UxVerificationFailure $failures 'MISSING_SIGNOFF' `
                "The latest trusted sign-off artifact for run $selectedRunId has expired."
        } else {
            try {
                if ([string]::IsNullOrWhiteSpace($ArtifactDirectory)) {
                    $ArtifactDirectory = Join-Path ([IO.Path]::GetTempPath()) `
                        "mediamatch-ux-$([guid]::NewGuid().ToString('N'))"
                }
                $bundleRoot = Expand-UxArtifactBundle -Repository $Repository `
                    -Artifact $artifact -Root $ArtifactDirectory
                $signoffPath = Join-Path $bundleRoot 'ux-signoff.json'
                $manifestPath = Join-Path $bundleRoot 'manifest.json'
                if (-not (Test-Path -LiteralPath $signoffPath -PathType Leaf) -or
                    -not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
                    throw 'ux-signoff.json or manifest.json is missing.'
                }
                Test-UxJsonSchema -Path $signoffPath -SchemaPath $SchemaPath
                $signoff = Get-Content -LiteralPath $signoffPath -Raw |
                    ConvertFrom-Json -ErrorAction Stop
                $artifactHashEntries = Test-UxManifest -BundleRoot $bundleRoot `
                    -ManifestPath $manifestPath -HeadSha $HeadSha
            } catch {
                Add-UxVerificationFailure $failures 'INTEGRITY_FAILURE' `
                    "Sign-off schema or evidence integrity validation failed: $($_.Exception.Message)"
            }
        }

        if ([string](Get-UxObjectProperty $selectedRun 'conclusion') -ne 'success') {
            Add-UxVerificationFailure $failures 'INTEGRITY_FAILURE' `
                "The selected trusted run did not complete successfully; conclusion is '$(
                    Get-UxObjectProperty $selectedRun 'conclusion')'."
        }

        try {
            $attestationArtifact = Get-UxAttestationArtifact -Repository $Repository `
                -HeadSha $HeadSha -RunId $selectedRunId
            if ($null -eq $attestationArtifact) {
                throw 'Pre-build target attestation artifact is missing or expired.'
            }
            $attestationRoot = Expand-UxArtifactBundle -Repository $Repository `
                -Artifact $attestationArtifact -Root $ArtifactDirectory
        } catch {
            Add-UxVerificationFailure $failures 'INTEGRITY_FAILURE' `
                "Pre-build attestation is unavailable: $($_.Exception.Message)"
        }
    }

    if ($null -ne $signoff) {
        if ([string](Get-UxObjectProperty $signoff 'repository') -ne $Repository -or
            [int](Get-UxObjectProperty $signoff 'pr_number') -ne $PrNumber) {
            Add-UxVerificationFailure $failures 'UNTRUSTED_PROVENANCE' `
                'Sign-off repository or pull request does not match the requested review.'
        }
        if ([string](Get-UxObjectProperty $signoff 'head_sha') -ne $HeadSha) {
            Add-UxVerificationFailure $failures 'STALE_EVIDENCE' `
                'Sign-off head_sha does not exactly match the live pull request head.'
        }
        $run = Get-UxObjectProperty $signoff 'run'
        if ([long](Get-UxObjectProperty $run 'id') -ne $selectedRunId) {
            Add-UxVerificationFailure $failures 'UNTRUSTED_PROVENANCE' `
                'Sign-off run id does not match the selected trusted run.'
        }
        try {
            $expectedContractHash = (Get-FileHash -LiteralPath $ContractPath `
                -Algorithm SHA256).Hash.ToLowerInvariant()
            $actualContractHash = [string](Get-UxObjectProperty `
                (Get-UxObjectProperty $signoff 'review') 'reviewer_contract_sha256')
            if ($actualContractHash -ne $expectedContractHash) {
                Add-UxVerificationFailure $failures 'UNTRUSTED_PROVENANCE' `
                    'Reviewer contract SHA-256 does not match the trusted default-branch contract.'
            }
        } catch {
            Add-UxVerificationFailure $failures 'UNTRUSTED_PROVENANCE' `
                "Trusted reviewer contract could not be hashed: $($_.Exception.Message)"
        }

        $os = Get-UxObjectProperty $signoff 'os'
        $session = Get-UxObjectProperty $signoff 'session'
        $target = Get-UxObjectProperty $signoff 'target'
        if ([int](Get-UxObjectProperty $os 'product_type') -ne 1 -or
            [int](Get-UxObjectProperty $os 'build_number') -lt 22000 -or
            (Get-UxObjectProperty $session 'interactive') -ne $true -or
            [int](Get-UxObjectProperty $session 'id') -lt 1 -or
            (Get-UxObjectProperty $session 'explorer_present') -ne $true -or
            (Get-UxObjectProperty $target 'disposable') -ne $true -or
            [string](Get-UxObjectProperty $target 'isolation_mode') -ne 'hyperv-checkpoint-ephemeral') {
            Add-UxVerificationFailure $failures 'WRONG_TARGET' `
                'Evidence was not produced by an interactive disposable Windows 11 Workstation Session >= 1.'
        }

        $review = Get-UxObjectProperty $signoff 'review'
        if ([string](Get-UxObjectProperty $review 'scope') -ne 'full') {
            Add-UxVerificationFailure $failures 'SCOPED_REVIEW_REJECTED' `
                "Review scope is '$((Get-UxObjectProperty $review 'scope'))', not 'full'."
        }
        $reviewVerdict = [string](Get-UxObjectProperty $review 'verdict')
        if ((Get-UxObjectProperty $review 'independent_reviewer_executed') -ne $true -or
            $reviewVerdict -in @('', 'NOT_SIGNED_OFF', 'BLOCKED', 'NOT_APPLICABLE')) {
            Add-UxVerificationFailure $failures 'NOT_SIGNED_OFF' `
                "Independent reviewer did not execute a sign-off verdict; verdict is '$reviewVerdict'."
        } elseif ($reviewVerdict -eq 'REJECTED') {
            Add-UxVerificationFailure $failures 'REVIEWER_REJECTED' `
                'The independent reviewer rejected the Windows 11 UI evidence.'
        }

        $evidencePaths = Get-UxObjectProperty $signoff 'evidence'
        foreach ($required in @('capture_result', 'reviewer_output')) {
            $path = [string](Get-UxObjectProperty $evidencePaths $required)
            if ([string]::IsNullOrWhiteSpace($path) -or
                $null -eq $artifactHashEntries -or
                -not $artifactHashEntries.Contains($path.Replace('\', '/'))) {
                Add-UxVerificationFailure $failures 'INTEGRITY_FAILURE' `
                    "Required evidence '$required' is not listed in the manifest."
            }
        }
    }

    if ($null -ne $attestationRoot) {
        try {
            $attestationPath = Join-Path $attestationRoot 'target-attestation.json'
            if (-not (Test-Path -LiteralPath $attestationPath -PathType Leaf)) {
                throw 'target-attestation.json is missing.'
            }
            $attestation = Get-Content -LiteralPath $attestationPath -Raw |
                ConvertFrom-Json -ErrorAction Stop
            $signoffOs = Get-UxObjectProperty $signoff 'os'
            $signoffSession = Get-UxObjectProperty $signoff 'session'
            $signoffTarget = Get-UxObjectProperty $signoff 'target'
            $attestationOs = Get-UxObjectProperty $attestation 'os'
            $attestationSession = Get-UxObjectProperty $attestation 'session'
            $attestationTarget = Get-UxObjectProperty $attestation 'target'
            if (([string](Get-UxObjectProperty $attestation 'repository') -ne $Repository) -or
                ([int](Get-UxObjectProperty $attestation 'pr_number') -ne $PrNumber) -or
                ([string](Get-UxObjectProperty $attestation 'head_sha') -ne $HeadSha) -or
                (ConvertTo-Json $signoffOs -Compress) -ne (ConvertTo-Json $attestationOs -Compress) -or
                (ConvertTo-Json $signoffSession -Compress) -ne (ConvertTo-Json $attestationSession -Compress) -or
                (ConvertTo-Json $signoffTarget -Compress) -ne (ConvertTo-Json $attestationTarget -Compress)) {
                throw 'The attestation disagrees with the sign-off binding or target facts.'
            }
        } catch {
            Add-UxVerificationFailure $failures 'INTEGRITY_FAILURE' `
                "Pre-build attestation validation failed: $($_.Exception.Message)"
        }
    }

    $precedence = @(
        'STATIC_BLOCKED',
        'MISSING_SIGNOFF',
        'STALE_EVIDENCE',
        'UNTRUSTED_PROVENANCE',
        'INTEGRITY_FAILURE',
        'WRONG_TARGET',
        'SCOPED_REVIEW_REJECTED',
        'NOT_SIGNED_OFF',
        'REVIEWER_REJECTED'
    )
    $orderedFailures = @(
        foreach ($code in $precedence) {
            $failures | Where-Object code -eq $code
        }
    )
    $code = if ($orderedFailures.Count -eq 0) { 'SIGNED_OFF' } else { $orderedFailures[0].code }
    [pscustomobject][ordered]@{
        verdict = if ($code -eq 'SIGNED_OFF') { 'SIGNED_OFF' } else { 'BLOCKED' }
        code = $code
        failures = @($orderedFailures)
        warnings = @($warnings)
        selected_run_id = $selectedRunId
    }
}

function Invoke-UxVerifierMain {
    param()
    foreach ($binding in @(
        @{ Name = 'Repository'; Value = $Repository },
        @{ Name = 'PrNumber'; Value = $PrNumber },
        @{ Name = 'HeadSha'; Value = $HeadSha },
        @{ Name = 'StaticResult'; Value = $StaticResult },
        @{ Name = 'SchemaPath'; Value = $SchemaPath },
        @{ Name = 'ContractPath'; Value = $ContractPath }
    )) {
        if ([string]::IsNullOrWhiteSpace([string]$binding.Value)) {
            throw "-$($binding.Name) is required when executing the verifier."
        }
    }
    $result = Invoke-UxSignoffVerification `
        -Repository $Repository -PrNumber $PrNumber -HeadSha $HeadSha `
        -StaticResult $StaticResult -SchemaPath $SchemaPath -ContractPath $ContractPath `
        -DefaultBranch $DefaultBranch -ArtifactDirectory $ArtifactDirectory
    $json = $result | ConvertTo-Json -Depth 8
    Write-Output $json
    if ($OutputJson) {
        $outputDirectory = Split-Path -Parent $OutputJson
        if ($outputDirectory) { New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null }
        Set-Content -LiteralPath $OutputJson -Value $json -Encoding utf8
    }
    if ($SummaryPath) {
        $command = ".\infra\ux-runner\hyperv\Invoke-HyperVUxReview.ps1 -PrNumber $PrNumber -HeadSha $HeadSha"
        $lines = @(
            '## Overall UX gate'
            ''
            "**Verdict:** $($result.verdict)"
            "**Code:** $($result.code)"
            ''
            if ($result.failures.Count -gt 0) {
                $result.failures | ForEach-Object { "- ``$($_.code)``: $($_.message)" }
            }
            ''
            "**Maintainer command:** ``$command``"
        )
        Add-Content -LiteralPath $SummaryPath -Value ($lines -join "`n") -Encoding utf8
    }
    if ($result.code -ne 'SIGNED_OFF') { exit 1 }
    exit 0
}

if ($MyInvocation.InvocationName -ne '.') {
    Invoke-UxVerifierMain
}

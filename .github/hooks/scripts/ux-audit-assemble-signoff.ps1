[Diagnostics.CodeAnalysis.SuppressMessageAttribute(
    'PSReviewUnusedParameter', '',
    Justification = 'Top-level parameters are consumed by the assembly workflow.')]
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][int]$PrNumber,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$BaseSha,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$HeadSha,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{64}\z')][string]$DiffSha256,
    [Parameter(Mandatory)][long]$RunId,
    [Parameter(Mandatory)][string]$RunUrl,
    [Parameter(Mandatory)][string]$EvidenceRoot,
    [Parameter(Mandatory)][string]$ReviewerOutput,
    [Parameter(Mandatory)][string]$AttestationPath,
    [Parameter(Mandatory)][long]$EvidenceArtifactId,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$EvidenceArtifactDigest,
    [Parameter(Mandatory)][long]$AttestationArtifactId,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$AttestationArtifactDigest,
    [Parameter(Mandatory)][string]$ContractPath,
    [Parameter(Mandatory)][string]$SchemaPath,
    [Parameter(Mandatory)][string]$OutputBundle
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-UxAssemblyProperty {
    param([AllowNull()]$InputObject, [Parameter(Mandatory)][string]$Name)
    if ($null -eq $InputObject) { return $null }
    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Test-UxAssemblyFile {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Label)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or
        (Get-Item -LiteralPath $Path).Length -eq 0) {
        throw "Required evidence is missing or empty: $Label"
    }
}

foreach ($path in @($EvidenceRoot, $ReviewerOutput, $AttestationPath, $ContractPath, $SchemaPath)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Required assembly input is unavailable: $path"
    }
}

$evidenceRootPath = [IO.Path]::GetFullPath($EvidenceRoot)
$outputBundlePath = [IO.Path]::GetFullPath($OutputBundle)
if ($outputBundlePath.StartsWith(
        "$evidenceRootPath$([IO.Path]::DirectorySeparatorChar)",
        [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The output bundle cannot be created inside the untrusted evidence root.'
}

$requiredEvidence = @(
    'complete-diff.txt'
    & (Join-Path $PSScriptRoot 'ux-audit-capture-files.ps1')
)
foreach ($relative in $requiredEvidence) {
    Test-UxAssemblyFile -Path (Join-Path $EvidenceRoot $relative) -Label $relative
}
if ((Get-FileHash -LiteralPath (Join-Path $EvidenceRoot 'complete-diff.txt') `
        -Algorithm SHA256).Hash -ne $DiffSha256) {
    throw 'The clean review diff changed before sign-off assembly.'
}
Test-UxAssemblyFile -Path $ReviewerOutput -Label 'reviewer-output.json'
Test-UxAssemblyFile -Path $AttestationPath -Label 'target-attestation.json'

$capture = Get-Content -LiteralPath (Join-Path $EvidenceRoot 'result.json') -Raw |
    ConvertFrom-Json -ErrorAction Stop
$reviewer = Get-Content -LiteralPath $ReviewerOutput -Raw |
    ConvertFrom-Json -ErrorAction Stop
$attestation = Get-Content -LiteralPath $AttestationPath -Raw |
    ConvertFrom-Json -ErrorAction Stop

if ([string](Get-UxAssemblyProperty $attestation 'repository') -ne $Repository -or
    [int](Get-UxAssemblyProperty $attestation 'pr_number') -ne $PrNumber -or
    [string](Get-UxAssemblyProperty $attestation 'head_sha') -ne $HeadSha -or
    [long](Get-UxAssemblyProperty $attestation 'run_id') -ne $RunId) {
    throw 'The pre-build attestation is not bound to this repository, pull request, revision, and run.'
}

$captured = @(
    (Get-UxAssemblyProperty $capture 'captures') |
        Where-Object { [string](Get-UxAssemblyProperty $_ 'status') -eq 'CAPTURED' }
)
$captureBlocked = @(Get-UxAssemblyProperty $capture 'blockedChecks')
$reviewerBlocked = @()
$reviewPayload = @(Get-UxAssemblyProperty $reviewer 'result') | Select-Object -First 1
if ($null -ne $reviewPayload) {
    $reviewerObject = Get-UxAssemblyProperty $reviewPayload 'reviewer'
    $reviewerBlocked = @(Get-UxAssemblyProperty $reviewerObject 'blockedChecks')
}

$allCapturePairs = $true
foreach ($theme in @('Light', 'Dark')) {
    foreach ($dimension in @('default', 'minimum', 'maximized')) {
        $captureMatches = @(
            $captured | Where-Object {
                [string](Get-UxAssemblyProperty $_ 'theme') -eq $theme -and
                [string](Get-UxAssemblyProperty $_ 'dimension') -eq $dimension
            }
        )
        if ($captureMatches.Count -ne 1) { $allCapturePairs = $false }
    }
}
$fullScope = $captured.Count -eq 6 -and $allCapturePairs -and $captureBlocked.Count -eq 0

$executed = [bool](Get-UxAssemblyProperty $reviewer 'executed')
$normalizedVerdict = [string](Get-UxAssemblyProperty $reviewer 'verdict')
$rawVerdict = [string](Get-UxAssemblyProperty $reviewer 'rawVerdict')
$verdict = if (-not $executed) {
    'NOT_SIGNED_OFF'
} elseif ($normalizedVerdict -eq 'SIGNED_OFF') {
    'SIGNED_OFF'
} elseif ($normalizedVerdict -eq 'NOT_SIGNED_OFF') {
    'REJECTED'
} else {
    'BLOCKED'
}

Remove-Item -LiteralPath $OutputBundle -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $OutputBundle | Out-Null
foreach ($relative in $requiredEvidence) {
    $destination = Join-Path $OutputBundle $relative
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
    Copy-Item -LiteralPath (Join-Path $EvidenceRoot $relative) -Destination $destination
}
Copy-Item -LiteralPath $ReviewerOutput -Destination (
    Join-Path $OutputBundle 'reviewer-output.json') -Force
Copy-Item -LiteralPath $AttestationPath -Destination (
    Join-Path $OutputBundle 'target-attestation.json') -Force

$contractHash = (Get-FileHash -LiteralPath $ContractPath -Algorithm SHA256).Hash.ToLowerInvariant()
$signoff = [ordered]@{
    schemaVersion = 1
    repository = $Repository
    pr_number = $PrNumber
    head_sha = $HeadSha
    created_at = [DateTimeOffset]::UtcNow.ToString('o')
    run = [ordered]@{
        id = $RunId
        url = $RunUrl
    }
    os = Get-UxAssemblyProperty $attestation 'os'
    session = Get-UxAssemblyProperty $attestation 'session'
    target = Get-UxAssemblyProperty $attestation 'target'
    review = [ordered]@{
        scope = if ($fullScope) { 'full' } else { 'scoped' }
        platform_scope = 'windows-preview'
        independent_reviewer_executed = $executed
        reviewer_contract_sha256 = $contractHash
        verdict = $verdict
        raw_verdict = $rawVerdict
        blockedChecks = @($captureBlocked) + @($reviewerBlocked)
    }
    evidence = [ordered]@{
        capture_result = 'result.json'
        reviewer_output = 'reviewer-output.json'
        manifest = 'manifest.json'
        attestation = 'target-attestation.json'
    }
}
$signoff | ConvertTo-Json -Depth 12 |
    Set-Content -LiteralPath (Join-Path $OutputBundle 'ux-signoff.json') -Encoding utf8

$files = [Collections.Generic.List[object]]::new()
Get-ChildItem -LiteralPath $OutputBundle -File -Recurse |
    Where-Object Name -ne 'manifest.json' |
    Sort-Object FullName |
    ForEach-Object {
        $relative = $_.FullName.Substring($OutputBundle.Length).TrimStart('\', '/').Replace('\', '/')
        $files.Add([ordered]@{
            path = $relative
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        })
    }
[ordered]@{
    schemaVersion = 1
    artifact = "ux-designer-signoff-$HeadSha"
    review_diff = [ordered]@{
        base_sha = $BaseSha
        head_sha = $HeadSha
        sha256 = $DiffSha256.ToLowerInvariant()
    }
    source_artifacts = [ordered]@{
        vm_evidence = [ordered]@{
            id = $EvidenceArtifactId
            sha256 = $EvidenceArtifactDigest.ToLowerInvariant()
        }
        prebuild_attestation = [ordered]@{
            id = $AttestationArtifactId
            sha256 = $AttestationArtifactDigest.ToLowerInvariant()
        }
    }
    files = @($files)
} | ConvertTo-Json -Depth 8 |
    Set-Content -LiteralPath (Join-Path $OutputBundle 'manifest.json') -Encoding utf8

Test-Json -Path (Join-Path $OutputBundle 'ux-signoff.json') -SchemaFile $SchemaPath |
    Out-Null
Write-Output $verdict

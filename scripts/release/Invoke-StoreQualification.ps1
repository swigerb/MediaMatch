#requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Receipt,
    [Parameter(Mandatory)][string]$Upload,
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][string]$X64,
    [Parameter(Mandatory)][string]$Arm64,
    [ValidateSet('InstalledX64','StaticArm64','InstalledArm64')][string]$Lane = 'InstalledX64',
    [string]$SignedCopy,
    [switch]$ExecuteOnApprovedGuest,
    [string]$GuestApproval,
    [string]$EvidenceDirectory,
    [string]$VerifyEvidenceDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'StoreQualification.Artifacts.ps1')
. (Join-Path $PSScriptRoot 'StoreQualification.Guest.ps1')

if ($ExecuteOnApprovedGuest -and (!$GuestApproval -or !$EvidenceDirectory -or !$SignedCopy)) {
    throw 'Guest execution requires a signed copy, private guest approval and a new evidence directory.'
}
if ($VerifyEvidenceDirectory -and ($ExecuteOnApprovedGuest -or !$SignedCopy -or $EvidenceDirectory)) {
    throw 'Evidence review is read-only and requires the exact signed copy, not an output directory.'
}
$arch = if ($Lane -eq 'InstalledX64') { 'x64' } else { 'arm64' }
$paths = @{ receipt = $Receipt; upload = $Upload; bundle = $Bundle; x64 = $X64; arm64 = $Arm64 }
if ($SignedCopy) { $paths.signed = $SignedCopy }
if ($GuestApproval) { $paths.approval = $GuestApproval }
$extensions = @{ receipt = '.json'; approval = '.json'; upload = '.msixupload'; bundle = '.msixbundle'; x64 = '.msix'; arm64 = '.msix'; signed = '.msix' }

# Pin each file against replacement between validation, deployment and WACK on Windows.
$locks = [Collections.Generic.List[IO.FileStream]]::new()
try {
    foreach ($key in @($paths.Keys)) {
        $file = Get-Item -LiteralPath $paths[$key]
        if ($file -isnot [IO.FileInfo] -or ($extensions.ContainsKey($key) -and $file.Extension -ne $extensions[$key])) {
            throw "Unexpected input file kind: $key."
        }
        $paths[$key] = $file.FullName
        $locks.Add($file.Open([IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read))
    }
    $r = Get-Content -Raw -LiteralPath $paths.receipt | ConvertFrom-Json
    $pri = Test-QualificationArtifacts $r $paths
    $evidence = [ordered]@{
        schema = 1; status = 'preflight-only'; lane = $Lane
        sourceSha = $r.sourceSha; buildRunId = $r.buildRunId; runAttempt = $r.runAttempt
        packageName = $r.name; expectedFamilyName = $r.familyName; version = $r.version
        receiptSha256 = (Get-FileHash -LiteralPath $paths.receipt).Hash
        sha256 = [ordered]@{ upload = $r.sha256.upload; bundle = $r.sha256.bundle; x64 = $r.sha256.x64; arm64 = $r.sha256.arm64 }
        priSha256 = $pri
        signedCopySha256 = $null; installed = $null; process = $null; wack = $null
    }
    if ($SignedCopy) {
        Assert-SignedDerivative $paths[$arch] $paths.signed
        $evidence.signedCopySha256 = (Get-FileHash -LiteralPath $paths.signed).Hash
    }
    if ($VerifyEvidenceDirectory) {
        Test-RetainedQualification $VerifyEvidenceDirectory $evidence $r $arch
        $evidence.status = 'retained-local-evidence-verified'
        return [pscustomobject]$evidence
    }
    if (!$ExecuteOnApprovedGuest -or !$PSCmdlet.ShouldProcess('approved disposable guest', $Lane)) {
        return [pscustomobject]$evidence
    }

    $approval = Get-Content -Raw -LiteralPath $paths.approval | ConvertFrom-Json
    $facts = Get-GuestFacts
    Assert-GuestApproval $approval $facts $Lane $evidence.receiptSha256 $evidence.signedCopySha256
    # Never overwrite/append prior evidence, even after a failed run.
    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidenceDirectory)
    Assert-GuestLocalPath (Get-Item -LiteralPath (Split-Path -Parent $output))
    foreach ($path in $paths.Values) { Assert-GuestLocalPath (Get-Item -LiteralPath $path) }
    $null = New-Item -ItemType Directory -Path $output -ErrorAction Stop
    $evidence.status = 'incomplete'
    $evidence.stage = 'guest-prerequisites'
    $evidence.guestBuild = $facts.build
    $evidence.hostArchitecture = $facts.osArch
    $evidence.startedUtc = [DateTime]::UtcNow.ToString('o')
    try {
        Invoke-ApprovedGuestRun $Lane $arch $paths.signed $r $output $evidence
        $evidence.status = 'local-observations-only'
    } finally {
        $evidence.finishedUtc = [DateTime]::UtcNow.ToString('o')
        $evidence | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $output 'qualification.json') -Encoding utf8NoBOM
    }
    [pscustomobject]$evidence
} finally {
    foreach ($stream in $locks) { $stream.Dispose() }
}

[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('Build', 'x64', 'arm64', 'Promote')][string]$Stage)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$sha = $env:GITHUB_SHA
if ($env:GITHUB_REPOSITORY -cne 'swigerb/MediaMatch' -or
    $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:GITHUB_REF -cne 'refs/heads/master' -or
    $sha -cnotmatch '\A[0-9a-f]{40}\z' -or $env:GITHUB_RUN_ID -notmatch '\A[1-9][0-9]*\z' -or
    $env:GITHUB_RUN_ATTEMPT -notmatch '\A[1-9][0-9]*\z') {
    throw 'Qualification requires an identified Actions attempt dispatched from integrated master.'
}
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$head = & git -C $repoRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $sha) { throw 'Checkout does not match the dispatched SHA.' }
function Assert-CurrentMaster {
    $tip = & git ls-remote --exit-code https://github.com/swigerb/MediaMatch.git refs/heads/master
    if ($LASTEXITCODE -ne 0 -or $tip -cne "$sha`trefs/heads/master") {
        throw 'Integrated master changed or could not be verified. Start a new qualification run.'
    }
}
function Get-ProvisionedPath([string]$Variable, [bool]$Directory = $false) {
    $path = [Environment]::GetEnvironmentVariable($Variable)
    if ([string]::IsNullOrWhiteSpace($path) -or -not [IO.Path]::IsPathFullyQualified($path)) {
        throw "Provision the absolute $Variable path on the trusted runner."
    }
    $item = Get-Item -LiteralPath $path
    if ($item.PSProvider.Name -ne 'FileSystem' -or $item.PSIsContainer -ne $Directory) {
        throw "Incorrect path type for $Variable."
    }
    return $item.FullName
}
function Get-OnlyFile([string]$Directory, [string]$Filter) {
    $files = @(Get-ChildItem -LiteralPath $Directory -Filter $Filter -Recurse -File)
    if ($files.Count -ne 1) { throw "Expected exactly one $Filter for this architecture." }
    return $files[0].FullName
}
function Assert-Hash([string]$Path, [string]$Expected) {
    if ($Expected -notmatch '\A[0-9a-fA-F]{64}\z' -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ine $Expected) {
        throw "Missing or mismatched build digest for $([IO.Path]::GetFileName($Path))."
    }
}

$run = "$($env:GITHUB_RUN_ID)-$($env:GITHUB_RUN_ATTEMPT)"
$key = "$sha-$run"
$staging = Get-ProvisionedPath MEDIAMATCH_STORE_STAGING_ROOT $true
$root = Join-Path $staging $key
$upload = Join-Path $root 'MediaMatch.msixupload'
$ledger = Join-Path $root 'store-build-evidence.json'
$evidence = Join-Path $root 'qualification.json'
$reservation = Get-Content -LiteralPath (Get-ProvisionedPath MEDIAMATCH_STORE_RESERVATION_FILE) -Raw | ConvertFrom-Json
$identity = @{
    ExpectedPackageName = $reservation.PackageName
    ExpectedPublisher = $reservation.Publisher
    ExpectedDisplayName = $reservation.DisplayName
    ExpectedPublisherDisplayName = $reservation.PublisherDisplayName
    ExpectedPackageFamilyName = $reservation.PackageFamilyName
    ExpectedVersion = $env:STORE_VERSION
}
$log = Join-Path $staging "$key-$Stage.log"
try {
    if ($Stage -eq 'Build') {
        Assert-CurrentMaster
        $env:DebugType = 'full'
        & "$PSScriptRoot\pack-store-bundle.ps1" @identity -StoreId $reservation.StoreId `
            -SourceSha $sha -BuildRun $run -ArtifactRoot $root -DotNetPath (Get-Command dotnet).Source `
            -PdbCmfPath (Get-ProvisionedPath MEDIAMATCH_STORE_PDBCMF) `
            -MakeAppxPath (Get-ProvisionedPath MEDIAMATCH_STORE_MAKEAPPX) *> $log
        "upload=$((Get-FileHash -LiteralPath $upload).Hash)" >> $env:GITHUB_OUTPUT
        "ledger=$((Get-FileHash -LiteralPath $ledger).Hash)" >> $env:GITHUB_OUTPUT
        return
    }

    Assert-Hash $upload $env:STORE_UPLOAD_SHA256
    Assert-Hash $ledger $env:STORE_LEDGER_SHA256
    $build = Get-Content -LiteralPath $ledger -Raw | ConvertFrom-Json
    $signTool = Get-ProvisionedPath MEDIAMATCH_STORE_SIGNTOOL
    if ($Stage -ne 'Promote') {
        $os = Get-CimInstance Win32_OperatingSystem
        if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or
            [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
            throw 'An interactive disposable Windows 11 client is required, not Server or session zero.'
        }
        $name = [IO.Path]::GetFileName((Get-OnlyFile (Join-Path $root "win-$Stage") '*.msix'))
        $package = Join-Path (Join-Path $root 'bundle-input') $name
        $record = @($build.Files | Where-Object Name -CEQ $name)
        if ($record.Count -ne 1) { throw 'Package missing or duplicated in the pinned build ledger.' }
        Assert-Hash $package $record[0].Sha256
        & "$PSScriptRoot\Invoke-StoreTargetQualification.ps1" @identity -Architecture $Stage `
            -UnsignedPackage $package -SignedPackage (Join-Path $root "signed\$Stage.msix") `
            -EvidenceDirectory $root -QualificationEvidence $evidence -ExpectedUploadPackageSha256 $record[0].Sha256 `
            -ExpectedUploadSha256 $env:STORE_UPLOAD_SHA256 -SourceCommit $sha -BuildRun $run -StoreId $reservation.StoreId `
            -SignToolPath $signTool -AppCertPath (Get-ProvisionedPath MEDIAMATCH_STORE_APPCERT) `
            -DisposableTargetAttestation (Get-ProvisionedPath MEDIAMATCH_STORE_ATTESTATION) `
            -TargetId $env:MEDIAMATCH_DISPOSABLE_TARGET_ID -AuthorizeDisposableTarget `
            -Confirmation 'INSTALL-AND-RUN-WACK ON DISPOSABLE TARGET' *> $log
        return
    }

    $artifacts = @{}
    foreach ($arch in @('x64','arm64')) {
        $archRoot = Join-Path $root "win-$arch"
        $leaf = [IO.Path]::GetFileName((Get-OnlyFile $archRoot '*.msix'))
        $artifacts["Expected${arch}Package"] = Join-Path (Join-Path $root 'bundle-input') $leaf
        $artifacts["Expected${arch}Symbols"] = Get-OnlyFile $archRoot '*.appxsym'
    }
    & "$PSScriptRoot\Test-StoreQualification.ps1" @identity @artifacts -Upload $upload `
        -ExpectedBundle (Join-Path $root 'MediaMatch.msixbundle') -BuildEvidence $ledger -Evidence $evidence `
        -ExpectedSourceCommit $sha -ExpectedBuildRun $run -ExpectedStoreId $reservation.StoreId -SignToolPath $signTool *> $log
    $releaseRoot = Get-ProvisionedPath MEDIAMATCH_STORE_QUALIFIED_ROOT $true
    $handoffPath = $releaseRoot.TrimEnd('\') + '\'
    $stagingPath = $staging.TrimEnd('\') + '\'
    if ($handoffPath.StartsWith($stagingPath, [StringComparison]::OrdinalIgnoreCase) -or
        $stagingPath.StartsWith($handoffPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Qualified handoff and private staging must be disjoint.'
    }
    $ready = Join-Path $releaseRoot $key
    $pending = Join-Path $releaseRoot ('.pending-' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $pending
    $copy = Join-Path $pending 'MediaMatch.msixupload'
    [IO.File]::Copy($upload, $copy, $false)
    Assert-Hash $copy $env:STORE_UPLOAD_SHA256
    Assert-CurrentMaster
    [IO.Directory]::Move($pending, $ready)
    "Qualified original Store upload: SHA-256 ``$env:STORE_UPLOAD_SHA256``, source ``$sha``, run ``$run``." >> $env:GITHUB_STEP_SUMMARY
} catch {
    # Native reports, signing diagnostics and host-specific paths stay off public Actions logs.
    $_ | Out-String | Add-Content -LiteralPath $log
    throw "Store $Stage failed. Inspect the private staging log for run $run. No release approval."
}

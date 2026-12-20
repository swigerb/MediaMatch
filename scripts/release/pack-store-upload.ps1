[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceSha,
    [string]$ArtifactRoot,
    [switch]$LocalValidation
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ($LocalValidation) {
    [xml]$template = Get-Content -LiteralPath (Join-Path $repo 'src\MediaMatch.App\Package.appxmanifest') -Raw
    $id = @{ version = $template.Package.Identity.Version; packageName = $template.Package.Identity.Name
             publisher = $template.Package.Identity.Publisher }
    $packArgs = @{ LocalValidation = $true }
    $verifyArgs = @{ LocalValidation = $true; ExpectedVersion = $id.version }
    $bundleName = 'LOCAL-VALIDATION-ONLY.msixbundle'
    $wrapperName = 'LOCAL-VALIDATION-ONLY.zip'
    $purpose = 'PLACEHOLDER rehearsal only; never upload'
} else {
    $id = & (Join-Path $PSScriptRoot 'Get-StoreIdentity.ps1')
    $packArgs = @{ ExpectedPackageName = $id.packageName; ExpectedPublisher = $id.publisher; ExpectedVersion = $id.version }
    $verifyArgs = $packArgs + @{ ExpectedDisplayName = $id.displayName; ExpectedPublisherDisplayName = $id.publisherDisplayName }
    $bundleName = 'MediaMatch-unsigned.msixbundle'
    $wrapperName = 'MediaMatch.msixupload'
    $purpose = 'Private unsigned qualification; not a submission'
}
$run = [guid]::NewGuid().ToString('N')
$root = if ($ArtifactRoot) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactRoot) }
        else { Join-Path $repo "artifacts\store-review\$run" }

function Assert-ReviewedSource {
    if ((git rev-parse HEAD) -cne $SourceSha -or (git status --porcelain --untracked-files=all)) {
        throw 'Store qualification requires a clean checkout at the exact reviewed SHA.'
    }
}

Push-Location $repo
try {
    Assert-ReviewedSource
    if (git status --porcelain --ignored -- src) { throw 'Start with fresh source; do not reuse build intermediates.' }
    if (Test-Path -LiteralPath $root) { throw 'Choose a new ArtifactRoot; existing evidence is never overwritten.' }
    $null = New-Item -ItemType Directory -Path $root
    $outputDir = (New-Item -ItemType Directory -Path (Join-Path $root 'output')).FullName
    $inputDir = (New-Item -ItemType Directory -Path (Join-Path $outputDir 'packages')).FullName
    $outputs = @{}
    $buildHashes = @{}
    foreach ($arch in 'x64','arm64') {
        Assert-ReviewedSource
        & (Join-Path $PSScriptRoot 'pack-store.ps1') -RuntimeIdentifier "win-$arch" -ArtifactRoot $root @packArgs
        $packages = @(Get-ChildItem -LiteralPath (Join-Path $root "win-$arch") -Recurse -File -Filter '*.msix')
        if ($packages.Count -ne 1) { throw "Expected one build output for $arch." }
        $outputs[$arch] = $packages[0].FullName
        $name = "MediaMatch-$arch.msix"
        $buildHashes[$name] = (Get-FileHash -LiteralPath $outputs[$arch] -Algorithm SHA256).Hash
        Copy-Item -LiteralPath $outputs[$arch] -Destination (Join-Path $inputDir $name)
    }

    # Use the x64 host tool from the same pinned BuildTools restore, not an
    # arbitrary executable on PATH or an independently downloaded SDK.
    $assets = Get-Content 'src\MediaMatch.App\obj\project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
    $sdk = @($assets.libraries.Keys | Where-Object { $_ -like 'Microsoft.Windows.SDK.BuildTools/*' })
    if ($sdk.Count -ne 1) { throw 'Expected one restored Windows SDK BuildTools version.' }
    $tools = @(foreach ($folder in $assets.packageFolders.Keys) {
        $path = Join-Path $folder $assets.libraries[$sdk[0]].path
        Get-ChildItem "$path\bin\*\x64\makeappx.exe" -File -ErrorAction SilentlyContinue
    })
    if ($tools.Count -ne 1) { throw 'Expected exactly one x64 MakeAppx from the pinned SDK.' }
    $bundle = Join-Path $outputDir $bundleName
    & $tools[0].FullName bundle /no /bv $id.version /d $inputDir /p $bundle

    $upload = Join-Path $outputDir 'upload.pending'
    $zip = [IO.Compression.ZipFile]::Open($upload, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $bundle, [IO.Path]::GetFileName($bundle), [IO.Compression.CompressionLevel]::NoCompression)
    } finally { $zip.Dispose() }
    $hashes = & (Join-Path $PSScriptRoot 'Test-StoreUpload.ps1') -Bundle $bundle -Upload $upload `
        -X64Package $outputs.x64 -Arm64Package $outputs.arm64 @verifyArgs
    foreach ($name in $buildHashes.Keys) {
        if ($hashes[$name] -cne $buildHashes[$name]) { throw "Build output changed: $name" }
    }
    Assert-ReviewedSource
    [ordered]@{
        purpose = $purpose
        run = $run; verifiedUtc = [datetime]::UtcNow.ToString('o'); sourceSha = $SourceSha
        identity = $id; configuration = 'Release'; rids = @('win-x64','win-arm64')
        dotnetSdk = (dotnet --version); windowsBuildTools = $sdk[0]
        symbols = 'omitted (no Store crash analytics)'; sha256 = $hashes
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $outputDir 'verification.pending') -Encoding utf8
    Rename-Item -LiteralPath $upload -NewName $wrapperName
    # The receipt is the completion marker. Do not rename a directory holding
    # large packages that may still be open in a Windows file indexer.
    Rename-Item -LiteralPath (Join-Path $outputDir 'verification.pending') -NewName 'verification.json'
    Write-Output "Verified private Store run $run at source $SourceSha."
} finally { Pop-Location }

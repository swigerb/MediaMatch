[CmdletBinding()]
param(
    [string]$DotNetPath = (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
    [string]$VpkPath = (Join-Path $env:USERPROFILE '.dotnet\tools\vpk.exe'),
    [string]$Version,
    [string]$ArtifactRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$ProjectPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\MediaMatch.App.csproj'
$BuildPropertiesPath = Join-Path $RepositoryRoot 'Directory.Build.props'
$IconPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\Assets\AppIcon.ico'
$SplashImagePath = Join-Path $RepositoryRoot 'site\assets\media-match-logo.jpg'
$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'

function Invoke-Checked {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & $Path @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Path failed with exit code $LASTEXITCODE."
    }
}

function Assert-SameFile {
    param(
        [Parameter(Mandatory)]
        [string]$SourcePath,
        [Parameter(Mandatory)]
        [string]$PublishedPath
    )

    $sourceHash = (Get-FileHash -LiteralPath $SourcePath -Algorithm SHA256).Hash
    $publishedHash = (Get-FileHash -LiteralPath $PublishedPath -Algorithm SHA256).Hash
    if ($sourceHash -ne $publishedHash) {
        throw "Published file differs from $SourcePath`: $PublishedPath"
    }
}

function Get-StreamHash {
    param(
        [Parameter(Mandatory)]
        [System.IO.Stream]$Stream
    )

    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha256.ComputeHash($Stream)
        return ($hash | ForEach-Object { $_.ToString('x2') }) -join ''
    }
    finally {
        $sha256.Dispose()
    }
}

function Assert-NoForbiddenImdbData {
    param(
        [Parameter(Mandatory)]
        [string]$Directory
    )

    $forbidden = @(Get-ChildItem -LiteralPath $Directory -File -Recurse | Where-Object {
        $_.Name -like '*.tsv.gz' -or
        $_.Name -eq 'imdb.db' -or
        $_.Name -like 'imdb.db.*'
    })
    if ($forbidden.Count -ne 0) {
        throw "Published payload contains forbidden IMDb data: $(
            ($forbidden | Select-Object -ExpandProperty FullName) -join ', ')"
    }
}

foreach ($toolPath in @($DotNetPath, $VpkPath)) {
    if (-not (Test-Path -LiteralPath $toolPath -PathType Leaf)) {
        throw "Required tool not found: $toolPath"
    }
}

if (-not (Test-Path -LiteralPath $IconPath -PathType Leaf)) {
    throw "Required package icon not found: $IconPath"
}

foreach ($brandingPath in @(
    $SplashImagePath
)) {
    if (-not (Test-Path -LiteralPath $brandingPath -PathType Leaf)) {
        throw "Required installer branding file not found: $brandingPath"
    }
}

$velopackNodes = @(Select-Xml -LiteralPath $ProjectPath `
    -XPath "/Project/ItemGroup/PackageReference[@Include='Velopack']/@Version")
if ($velopackNodes.Count -ne 1 -or [string]::IsNullOrWhiteSpace($velopackNodes[0].Node.Value)) {
    throw "Expected exactly one Velopack PackageReference in $ProjectPath."
}

$expectedVpkVersion = [System.Version]$velopackNodes[0].Node.Value
$vpkVersion = [System.Version](Get-Item -LiteralPath $VpkPath).VersionInfo.FileVersion
$vpkVersionText = "$($vpkVersion.Major).$($vpkVersion.Minor).$($vpkVersion.Build)"
if ($vpkVersionText -ne $expectedVpkVersion.ToString(3)) {
    throw "vpk $vpkVersionText does not match Velopack $($expectedVpkVersion.ToString(3)). Pass a matching -VpkPath."
}

$versionNodes = @(Select-Xml -LiteralPath $BuildPropertiesPath -XPath '/Project/PropertyGroup/Version')
if ($versionNodes.Count -ne 1 -or [string]::IsNullOrWhiteSpace($versionNodes[0].Node.InnerText)) {
    throw "Expected exactly one non-empty Version property in $BuildPropertiesPath."
}

$projectVersion = $versionNodes[0].Node.InnerText.Trim()
if (-not [string]::IsNullOrWhiteSpace($Version) -and
    -not [string]::Equals($Version, $projectVersion, [StringComparison]::Ordinal)) {
    throw "Requested version '$Version' does not match project Version '$projectVersion'."
}

$ReleaseNotesPath = Join-Path $RepositoryRoot "docs\releases\windows-$projectVersion.md"
if (-not (Test-Path -LiteralPath $ReleaseNotesPath -PathType Leaf)) {
    throw "Required release notes not found for version '$projectVersion': $ReleaseNotesPath"
}

$releaseLabel = $projectVersion
if ($projectVersion -match '^[0-9]+\.[0-9]+\.[0-9]+-(?<label>[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)*)$') {
    $releaseLabel = $Matches['label']
}

$releaseRoot = if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    Join-Path $RepositoryRoot "artifacts\$releaseLabel"
}
else {
    [System.IO.Path]::GetFullPath($ArtifactRoot)
}
$PublishDirectory = Join-Path $releaseRoot 'publish\win-x64'
$OutputDirectory = Join-Path $releaseRoot 'velopack'

foreach ($artifactDirectory in @($PublishDirectory, $OutputDirectory)) {
    if (Test-Path -LiteralPath $artifactDirectory) {
        Remove-Item -LiteralPath $artifactDirectory -Recurse -Force
    }

    New-Item -ItemType Directory -Path $artifactDirectory -Force | Out-Null
}

Invoke-Checked -Path $DotNetPath -Arguments @(
    'restore',
    $ProjectPath,
    '--runtime',
    'win-x64',
    '--source',
    $NuGetSource
)

Invoke-Checked -Path $DotNetPath -Arguments @(
    'publish',
    $ProjectPath,
    '--no-restore',
    '--configuration',
    'Release',
    '--runtime',
    'win-x64',
    '--self-contained',
    'true',
    '--output',
    $PublishDirectory,
    '-p:Platform=x64',
    '-p:MediaMatchVelopack=true',
    '-p:PublishProfile='
)

$mainExecutable = Join-Path $PublishDirectory 'MediaMatch.App.exe'
if (-not (Test-Path -LiteralPath $mainExecutable -PathType Leaf)) {
    throw "Published payload is missing the expected entry point: $mainExecutable"
}

$mainExecutableMetadata = [Diagnostics.FileVersionInfo]::GetVersionInfo($mainExecutable)
if ($mainExecutableMetadata.ProductName -ne 'Media Match' -or
    $mainExecutableMetadata.FileDescription -ne 'Media Match') {
    throw "Published executable metadata is not branded as Media Match."
}

Add-Type -AssemblyName System.Drawing
$mainExecutableIcon = [System.Drawing.Icon]::ExtractAssociatedIcon($mainExecutable)
if ($null -eq $mainExecutableIcon) {
    throw 'Published executable does not contain an extractable application icon.'
}
$mainExecutableIcon.Dispose()

$brandingAssets = @{
    'Assets\AppIcon.ico' = $IconPath
    'Assets\StoreLogo.png' = Join-Path $RepositoryRoot 'src\MediaMatch.App\Assets\StoreLogo.png'
    'Assets\MediaMatch_Logo.png' = Join-Path $RepositoryRoot 'src\MediaMatch.App\Assets\MediaMatch_Logo.png'
}
foreach ($relativePath in $brandingAssets.Keys) {
    $publishedBrandingAsset = Join-Path $PublishDirectory $relativePath
    if (-not (Test-Path -LiteralPath $publishedBrandingAsset -PathType Leaf)) {
        throw "Published payload is missing branding asset: $relativePath"
    }
    Assert-SameFile -SourcePath $brandingAssets[$relativePath] -PublishedPath $publishedBrandingAsset
}

$noticeSources = @{
    'LICENSE.txt' = Join-Path $RepositoryRoot 'LICENSE'
    'THIRD_PARTY_NOTICES.md' = Join-Path $RepositoryRoot 'THIRD_PARTY_NOTICES.md'
}
$licenseSourceDirectory = Join-Path $RepositoryRoot 'THIRD_PARTY_LICENSES'
$publishedLicenseDirectory = Join-Path $PublishDirectory 'THIRD_PARTY_LICENSES'

foreach ($noticeName in $noticeSources.Keys) {
    $publishedNotice = Join-Path $PublishDirectory $noticeName
    if (-not (Test-Path -LiteralPath $noticeSources[$noticeName] -PathType Leaf)) {
        throw "Required notice source is missing: $($noticeSources[$noticeName])"
    }
    if (-not (Test-Path -LiteralPath $publishedNotice -PathType Leaf)) {
        throw "Published payload is missing required notice file: $publishedNotice"
    }
    Assert-SameFile -SourcePath $noticeSources[$noticeName] -PublishedPath $publishedNotice
    Write-Host "Published $noticeName from $($noticeSources[$noticeName])"
}

if (-not (Test-Path -LiteralPath $licenseSourceDirectory -PathType Container)) {
    throw "Required third-party license source is missing: $licenseSourceDirectory"
}
if (-not (Test-Path -LiteralPath $publishedLicenseDirectory -PathType Container)) {
    throw "Published payload is missing third-party license directory: $publishedLicenseDirectory"
}

$thirdPartyLicenseFiles = @(Get-ChildItem -LiteralPath $licenseSourceDirectory -File -Recurse)
if ($thirdPartyLicenseFiles.Count -eq 0) {
    throw "Required third-party license source contains no files: $licenseSourceDirectory"
}
foreach ($sourceFile in $thirdPartyLicenseFiles) {
    $relativePath = [System.IO.Path]::GetRelativePath($licenseSourceDirectory, $sourceFile.FullName)
    $publishedFile = Join-Path $publishedLicenseDirectory $relativePath
    if (-not (Test-Path -LiteralPath $publishedFile -PathType Leaf)) {
        throw "Published payload is missing third-party license file: $publishedFile"
    }
    Assert-SameFile -SourcePath $sourceFile.FullName -PublishedPath $publishedFile
    Write-Host "Published THIRD_PARTY_LICENSES\$relativePath from $($sourceFile.FullName)"
}

Assert-NoForbiddenImdbData -Directory $PublishDirectory

Invoke-Checked -Path $VpkPath -Arguments @(
    'pack',
    '--packId',
    'MediaMatch.Desktop',
    '--packVersion',
    $projectVersion,
    '--packTitle',
    'Media Match',
    '--packAuthors',
    'MediaMatch Contributors',
    '--packDir',
    $PublishDirectory,
    '--mainExe',
    'MediaMatch.App.exe',
    '--icon',
    $IconPath,
    '--splashImage',
    $SplashImagePath,
    '--splashProgressColor',
    '#4F8BFF',
    '--channel',
    'win-x64-preview',
    '--runtime',
    'win-x64',
    '--releaseNotes',
    $ReleaseNotesPath,
    '--shortcuts',
    'Desktop,StartMenuRoot',
    '--outputDir',
    $OutputDirectory
)

$fullPackage = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Filter '*-full.nupkg')
if ($fullPackage.Count -ne 1) {
    throw "Expected exactly one Velopack full package, found $($fullPackage.Count)."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($fullPackage[0].FullName)
try {
    $forbiddenArchiveEntries = @($archive.Entries | Where-Object {
        $fileName = [System.IO.Path]::GetFileName($_.FullName)
        $fileName -like '*.tsv.gz' -or
        $fileName -eq 'imdb.db' -or
        $fileName -like 'imdb.db.*'
    })
    if ($forbiddenArchiveEntries.Count -ne 0) {
        throw "Velopack payload contains forbidden IMDb data: $(
            ($forbiddenArchiveEntries | Select-Object -ExpandProperty FullName) -join ', ')"
    }
    foreach ($relativePath in $brandingAssets.Keys) {
        $expectedSuffix = $relativePath.Replace('\', '/')
        $entry = @($archive.Entries | Where-Object {
            $_.FullName.EndsWith($expectedSuffix, [StringComparison]::OrdinalIgnoreCase)
        })
        if ($entry.Count -ne 1) {
            throw "Velopack payload must contain exactly one $expectedSuffix entry, found $($entry.Count)."
        }
        $stream = $entry[0].Open()
        try {
            $entryHash = Get-StreamHash -Stream $stream
        }
        finally {
            $stream.Dispose()
        }
        $sourceHash = (Get-FileHash -LiteralPath $brandingAssets[$relativePath] -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($entryHash -ne $sourceHash) {
            throw "Velopack $expectedSuffix entry differs from $($brandingAssets[$relativePath])."
        }
    }
    foreach ($noticeName in $noticeSources.Keys) {
        $entry = @($archive.Entries | Where-Object {
            [System.IO.Path]::GetFileName($_.FullName) -eq $noticeName
        })
        if ($entry.Count -ne 1) {
            throw "Velopack payload must contain exactly one $noticeName entry, found $($entry.Count)."
        }
        $stream = $entry[0].Open()
        try {
            $entryHash = Get-StreamHash -Stream $stream
        }
        finally {
            $stream.Dispose()
        }
        $sourceHash = (Get-FileHash -LiteralPath $noticeSources[$noticeName] -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($entryHash -ne $sourceHash) {
            throw "Velopack $noticeName entry differs from $($noticeSources[$noticeName])."
        }
        Write-Host "Packaged $($entry[0].FullName) from $($noticeSources[$noticeName])"
    }
    foreach ($sourceFile in $thirdPartyLicenseFiles) {
        $relativePath = [System.IO.Path]::GetRelativePath(
            $licenseSourceDirectory,
            $sourceFile.FullName).Replace('\', '/')
        $expectedSuffix = "THIRD_PARTY_LICENSES/$relativePath"
        $entry = @($archive.Entries | Where-Object {
            $_.FullName.EndsWith($expectedSuffix, [StringComparison]::OrdinalIgnoreCase)
        })
        if ($entry.Count -ne 1) {
            throw "Velopack payload must contain exactly one $expectedSuffix entry, found $($entry.Count)."
        }
        $stream = $entry[0].Open()
        try {
            $entryHash = Get-StreamHash -Stream $stream
        }
        finally {
            $stream.Dispose()
        }
        $sourceHash = (Get-FileHash -LiteralPath $sourceFile.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($entryHash -ne $sourceHash) {
            throw "Velopack $expectedSuffix entry differs from $($sourceFile.FullName)."
        }
        Write-Host "Packaged $($entry[0].FullName) from $($sourceFile.FullName)"
    }
}
finally {
    $archive.Dispose()
}

Get-ChildItem -LiteralPath $OutputDirectory -File |
    Sort-Object Name |
    ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        '{0}  {1}' -f $hash, $_.FullName
    }

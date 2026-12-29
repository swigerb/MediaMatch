[CmdletBinding()]
param(
    [string]$DotNetPath = (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
    [string]$VpkPath = (Join-Path $env:USERPROFILE '.dotnet\tools\vpk.exe'),
    [string]$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json',
    [string]$Version,
    [string]$SourceSha,
    [string]$ArtifactRoot,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier = 'win-x64',
    # The full package of the previous release. With it, the output also has a small update from that version.
    [string]$PreviousPackage
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$ProjectPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\MediaMatch.App.csproj'
$BuildPropertiesPath = Join-Path $RepositoryRoot 'Directory.Build.props'
$IconPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\Assets\AppIcon.ico'
$SplashImagePath = Join-Path $RepositoryRoot 'site\assets\media-match-logo.jpg'
$Platform = if ($RuntimeIdentifier -eq 'win-arm64') {
    'arm64'
}
else {
    'x64'
}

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

function Get-VelopackChannel {
    param(
        [Parameter(Mandatory)]
        [string]$Xml
    )

    try {
        $document = [xml]$Xml
    }
    catch {
        throw "sq.version is not valid XML: $($_.Exception.Message)"
    }

    $channelNode = $document.SelectSingleNode(
        "/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='channel']")
    $packageChannel = if ($null -eq $channelNode) { '' } else { $channelNode.InnerText.Trim() }
    if ([string]::IsNullOrWhiteSpace($packageChannel)) {
        throw 'sq.version is missing the required package/metadata/channel element.'
    }
    return $packageChannel
}

function Assert-VelopackPackageChannel {
    param(
        [Parameter(Mandatory)]
        [System.IO.Compression.ZipArchive]$Archive,
        [Parameter(Mandatory)]
        [string]$ExpectedChannel
    )

    $entries = @($Archive.Entries | Where-Object FullName -ceq 'lib/app/sq.version')
    if ($entries.Count -ne 1) {
        throw "Velopack payload must contain exactly one lib/app/sq.version entry, " +
            "found $($entries.Count)."
    }

    $stream = $entries[0].Open()
    $reader = [IO.StreamReader]::new($stream)
    try {
        $packageChannel = Get-VelopackChannel -Xml $reader.ReadToEnd()
    }
    finally {
        $reader.Dispose()
    }

    if ($packageChannel -cne $ExpectedChannel) {
        throw "sq.version channel '$packageChannel' does not equal expected " +
            "'$ExpectedChannel'."
    }
}

function Write-ReleaseProvenance {
    param(
        [Parameter(Mandatory)]
        [string]$Message
    )

    Write-Information -MessageData $Message -InformationAction Continue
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

function Assert-NoUnusedWindowsAppSdkFiles {
    param(
        [Parameter(Mandatory)]
        [string]$Directory
    )

    # These come from the all-in-one Microsoft.WindowsAppSDK package, which the app must not reference.
    $unused = @(Get-ChildItem -LiteralPath $Directory -File -Recurse | Where-Object {
        $_.Name -match ('^(?:DirectML|DWriteCore|onnxruntime.*|Microsoft\.ML\..+|' +
            'Microsoft\.Windows\.(?:AI|Search|SemanticSearch|Widgets|Workloads)(?:\..+)?)\.(?:dll|winmd|pri)$')
    })
    if ($unused.Count -ne 0) {
        throw "Published payload contains unused Windows App SDK components: $(
            ($unused | Select-Object -ExpandProperty Name) -join ', ')"
    }
}

function Assert-NoLeftoverFrameworkFiles {
    param(
        [Parameter(Mandatory)]
        [string]$Directory
    )

    $root = (Get-Item -LiteralPath $Directory).FullName
    $leftovers = @(Get-ChildItem -LiteralPath $Directory -File -Recurse | Where-Object {
        $_.Name -match '^(?:createdump\.exe|mscordaccore.*\.dll|mscordbi\.dll|Microsoft\.DiaSymReader\.Native\..+\.dll)$' -or
        ($_.Directory.FullName -ne $root -and $_.Name -match '\.(?:mui|resources\.dll)$' -and
            $_.Directory.Name -notmatch '^(?:en|de|es|fr|ja)(?:-|$)')
    })
    if ($leftovers.Count -ne 0) {
        throw "Published payload contains debugging files or languages the app does not offer: $(
            ($leftovers | ForEach-Object { "$($_.Directory.Name)/$($_.Name)" }) -join ', ')"
    }

    # Without its .mui file, WinUI shows its own text (menus, screen reader names) in English.
    foreach ($language in 'en-us', 'de-DE', 'es-ES', 'fr-FR', 'ja-JP') {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory "$language/Microsoft.ui.xaml.dll.mui") -PathType Leaf)) {
            throw "Published payload is missing the interface framework's $language text."
        }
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

if ([string]::IsNullOrWhiteSpace($NuGetSource)) {
    throw 'NuGetSource cannot be empty.'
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

$headSha = (& git -C $RepositoryRoot rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0 -or "$headSha".Trim() -notmatch '^[0-9a-fA-F]{40}$') {
    throw 'Unable to read a full 40-character source SHA.'
}
$headSha = "$headSha".Trim().ToLowerInvariant()
if (-not [string]::IsNullOrWhiteSpace($SourceSha) -and
    -not [string]::Equals($SourceSha, $headSha, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Requested source SHA '$SourceSha' does not match HEAD '$headSha'."
}

$channelScript = Join-Path $PSScriptRoot 'Get-WindowsVelopackChannel.ps1'
$channel = & $channelScript `
    -Version $projectVersion `
    -RuntimeIdentifier $RuntimeIdentifier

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
$PublishDirectory = Join-Path $releaseRoot "publish\$RuntimeIdentifier"
$OutputDirectory = Join-Path $releaseRoot 'velopack'
$ReleaseDirectory = Join-Path $releaseRoot 'release'

foreach ($artifactDirectory in @($PublishDirectory, $OutputDirectory, $ReleaseDirectory)) {
    if (Test-Path -LiteralPath $artifactDirectory) {
        Remove-Item -LiteralPath $artifactDirectory -Recurse -Force
    }

    New-Item -ItemType Directory -Path $artifactDirectory -Force | Out-Null
}

Invoke-Checked -Path $DotNetPath -Arguments @(
    'restore',
    $ProjectPath,
    '--runtime',
    $RuntimeIdentifier,
    '-p:MediaMatchVelopack=true',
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
    $RuntimeIdentifier,
    '--self-contained',
    'true',
    '--output',
    $PublishDirectory,
    "-p:Platform=$Platform",
    '-p:MediaMatchVelopack=true',
    '-p:PublishProfile=',
    "-p:SourceRevisionId=$headSha",
    '-p:IncludeSourceRevisionInInformationalVersion=true'
)

$mainExecutable = Join-Path $PublishDirectory 'MediaMatch.App.exe'
if (-not (Test-Path -LiteralPath $mainExecutable -PathType Leaf)) {
    throw "Published payload is missing the expected entry point: $mainExecutable"
}

$explorerMenu = Join-Path $PublishDirectory 'MediaMatch.ExplorerMenu.dll'
if (-not (Test-Path -LiteralPath $explorerMenu -PathType Leaf)) {
    throw "Published payload is missing the File Explorer menu: $explorerMenu"
}

$mainExecutableMetadata = [Diagnostics.FileVersionInfo]::GetVersionInfo($mainExecutable)
if ($mainExecutableMetadata.ProductName -ne 'Media Match' -or
    $mainExecutableMetadata.FileDescription -ne 'Media Match') {
    throw "Published executable metadata is not branded as Media Match."
}

$mainAssembly = Join-Path $PublishDirectory 'MediaMatch.App.dll'
if (-not (Test-Path -LiteralPath $mainAssembly -PathType Leaf)) {
    throw "Published payload is missing the expected application assembly: $mainAssembly"
}
$expectedProductVersion = "$projectVersion+$headSha"
$mainAssemblyProductVersion =
    [Diagnostics.FileVersionInfo]::GetVersionInfo($mainAssembly).ProductVersion
if ($mainAssemblyProductVersion -ne $expectedProductVersion) {
    throw "MediaMatch.App.dll ProductVersion '$mainAssemblyProductVersion' does not equal " +
        "'$expectedProductVersion'."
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
    Write-ReleaseProvenance `
        -Message "Published $noticeName from $($noticeSources[$noticeName])"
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
    Write-ReleaseProvenance `
        -Message "Published THIRD_PARTY_LICENSES\$relativePath from $($sourceFile.FullName)"
}

Assert-NoForbiddenImdbData -Directory $PublishDirectory
Assert-NoUnusedWindowsAppSdkFiles -Directory $PublishDirectory
Assert-NoLeftoverFrameworkFiles -Directory $PublishDirectory

$hasSmallUpdate = -not [string]::IsNullOrWhiteSpace($PreviousPackage)
if ($hasSmallUpdate) {
    # vpk builds a small update from the older package in its output directory.
    $updaterPath = Join-Path (Split-Path -Parent $VpkPath) (
        ".store\vpk\$vpkVersionText\vpk\$vpkVersionText\vendor\update.exe")
    $basePackage = (Copy-Item -LiteralPath $PreviousPackage -Destination $OutputDirectory -PassThru).FullName
}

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
    $channel,
    '--runtime',
    $RuntimeIdentifier,
    '--releaseNotes',
    $ReleaseNotesPath,
    '--shortcuts',
    'Desktop,StartMenuRoot',
    '--outputDir',
    $OutputDirectory
)

if ($hasSmallUpdate) {
    & (Join-Path $PSScriptRoot 'Complete-SmallUpdate.ps1') `
        -UpdaterPath $updaterPath `
        -OutputDirectory $OutputDirectory `
        -BasePackage $basePackage `
        -Version $projectVersion `
        -Channel $channel
}

$fullPackage = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Filter '*-full.nupkg')
if ($fullPackage.Count -ne 1) {
    throw "Expected exactly one Velopack full package, found $($fullPackage.Count)."
}

$architectureVerification = $null
if ($RuntimeIdentifier -in @('win-x64', 'win-arm64')) {
    $peArchitectureScript = Join-Path $PSScriptRoot 'Assert-WindowsPeArchitecture.ps1'
    $architectureLabel = if ($RuntimeIdentifier -eq 'win-arm64') {
        'ARM64'
    }
    else {
        'x64'
    }
    $portablePackages = @(Get-ChildItem -LiteralPath $OutputDirectory -File `
        -Filter '*-Portable.zip')
    if ($portablePackages.Count -ne 1) {
        throw "Expected exactly one portable ZIP for $architectureLabel PE scanning, found $(
            $portablePackages.Count)."
    }
    $publishPeFiles = @(& $peArchitectureScript `
        -Directory $PublishDirectory `
        -RuntimeIdentifier $RuntimeIdentifier)
    $outputPeFiles = @(& $peArchitectureScript `
        -Directory $OutputDirectory `
        -RuntimeIdentifier $RuntimeIdentifier)

    $packageExtractDirectory = Join-Path ([System.IO.Path]::GetTempPath()) (
        "mediamatch-$($RuntimeIdentifier.Substring('win-'.Length))-package-" +
        [guid]::NewGuid().ToString('N'))
    try {
        $fullPackageExtractDirectory = Join-Path $packageExtractDirectory 'full'
        $portableExtractDirectory = Join-Path $packageExtractDirectory 'portable'
        New-Item -ItemType Directory `
            -Path $fullPackageExtractDirectory, $portableExtractDirectory -Force | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory(
            $fullPackage[0].FullName,
            $fullPackageExtractDirectory)
        [System.IO.Compression.ZipFile]::ExtractToDirectory(
            $portablePackages[0].FullName,
            $portableExtractDirectory)
        $packagePeFiles = @(& $peArchitectureScript `
            -Directory $fullPackageExtractDirectory `
            -RuntimeIdentifier $RuntimeIdentifier)
        $portablePeFiles = @(& $peArchitectureScript `
            -Directory $portableExtractDirectory `
            -RuntimeIdentifier $RuntimeIdentifier)
    }
    finally {
        if (Test-Path -LiteralPath $packageExtractDirectory) {
            Remove-Item -LiteralPath $packageExtractDirectory -Recurse -Force
        }
    }

    $architectureVerification = [ordered]@{
        runtimeIdentifier = $RuntimeIdentifier
        publishPeFiles = $publishPeFiles.Count
        packagePeFiles = $packagePeFiles.Count
        portablePeFiles = $portablePeFiles.Count
        outputPeFiles = $outputPeFiles.Count
        managedIlFiles = @(
            $publishPeFiles
            $packagePeFiles
            $portablePeFiles
            $outputPeFiles
        ) | Where-Object managedIl | Measure-Object | Select-Object -ExpandProperty Count
        resourceOnlyFiles = @(
            $publishPeFiles
            $packagePeFiles
            $portablePeFiles
            $outputPeFiles
        ) | Where-Object resourceOnly | Measure-Object | Select-Object -ExpandProperty Count
    }
}

$publishFiles = @(
    Get-ChildItem -LiteralPath $PublishDirectory -File -Recurse |
        Sort-Object FullName |
        ForEach-Object {
            [pscustomobject][ordered]@{
                path = [System.IO.Path]::GetRelativePath(
                    $PublishDirectory,
                    $_.FullName).Replace('\', '/')
                sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).
                    Hash.ToLowerInvariant()
                size = $_.Length
            }
        }
)
$packageOnlyPaths = @(
    'Media Match_ExecutionStub.exe',
    'sq.version',
    'Squirrel.exe'
)
$packageExcludedPaths = @()
$payloadFiles = @()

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
        Write-ReleaseProvenance `
            -Message "Packaged $($entry[0].FullName) from $($noticeSources[$noticeName])"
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
        Write-ReleaseProvenance `
            -Message "Packaged $($entry[0].FullName) from $($sourceFile.FullName)"
    }

    $payloadEntries = @($archive.Entries | Where-Object {
        $_.FullName.StartsWith('lib/app/', [StringComparison]::Ordinal) -and
        -not $_.FullName.EndsWith('/', [StringComparison]::Ordinal)
    })
    foreach ($publishFile in $publishFiles) {
        $entryName = "lib/app/$($publishFile.path)"
        $matchingEntries = @($payloadEntries | Where-Object FullName -eq $entryName)
        $excluded = $publishFile.path -eq 'createdump.exe' -or
            $publishFile.path.EndsWith('.pdb', [StringComparison]::OrdinalIgnoreCase)
        if ($excluded) {
            if ($matchingEntries.Count -ne 0) {
                throw "Velopack unexpectedly retained excluded publish file $($publishFile.path)."
            }
            $packageExcludedPaths += $publishFile.path
            continue
        }
        if ($matchingEntries.Count -ne 1) {
            throw "Velopack payload must contain exactly one $entryName entry, " +
                "found $($matchingEntries.Count)."
        }
        if ($matchingEntries[0].Length -ne $publishFile.size) {
            throw "Velopack payload size differs for $($publishFile.path)."
        }
        $stream = $matchingEntries[0].Open()
        try {
            $entryHash = Get-StreamHash -Stream $stream
        }
        finally {
            $stream.Dispose()
        }
        if ($entryHash -ne $publishFile.sha256) {
            throw "Velopack payload hash differs for $($publishFile.path)."
        }
    }

    $unexpectedPackageOnlyPaths = @(
        $payloadEntries |
            ForEach-Object { $_.FullName.Substring('lib/app/'.Length) } |
            Where-Object {
                $_ -notin @($publishFiles | ForEach-Object path) -and
                $_ -notin $packageOnlyPaths
            }
    )
    if ($unexpectedPackageOnlyPaths.Count -ne 0) {
        throw "Velopack added unexpected payload files: $(
            $unexpectedPackageOnlyPaths -join ', ')."
    }
    foreach ($packageOnlyPath in $packageOnlyPaths) {
        if (@($payloadEntries | Where-Object {
            $_.FullName -eq "lib/app/$packageOnlyPath"
        }).Count -ne 1) {
            throw "Velopack payload is missing expected package-only file $packageOnlyPath."
        }
    }
    Assert-VelopackPackageChannel -Archive $archive -ExpectedChannel $channel

    $payloadFiles = @(
        $payloadEntries |
            Sort-Object FullName |
            ForEach-Object {
                $stream = $_.Open()
                try {
                    $hash = Get-StreamHash -Stream $stream
                }
                finally {
                    $stream.Dispose()
                }
                [ordered]@{
                    path = $_.FullName.Substring('lib/app/'.Length)
                    sha256 = $hash
                    size = $_.Length
                }
            }
    )
}
finally {
    $archive.Dispose()
}

$setupFiles = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Recurse |
    Where-Object Name -like '*-Setup.exe')
if ($setupFiles.Count -ne 1) {
    throw "Expected exactly one Setup.exe in the Velopack output, found $($setupFiles.Count)."
}
$fullPackage = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Recurse |
    Where-Object Name -like '*-full.nupkg')
if ($fullPackage.Count -ne 1) {
    throw "Expected exactly one full nupkg in the Velopack output, found $($fullPackage.Count)."
}
$manifestFiles = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Recurse |
    Where-Object {
        $_.Name -match '^(releases|assets)\..+\.json$'
    })
if (@($manifestFiles | Where-Object Name -like 'releases.*.json').Count -eq 0 -or
    @($manifestFiles | Where-Object Name -like 'assets.*.json').Count -eq 0) {
    throw 'Velopack output is missing its releases or assets JSON manifest.'
}
$releaseIndexFiles = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Recurse |
    Where-Object Name -like 'RELEASES-*')
if ($releaseIndexFiles.Count -ne 1) {
    throw "Expected exactly one RELEASES file, found $($releaseIndexFiles.Count)."
}
$portableFiles = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Recurse |
    Where-Object Name -like '*-Portable.zip')
if ($portableFiles.Count -ne 1) {
    throw "Expected exactly one portable ZIP, found $($portableFiles.Count)."
}

Copy-Item -LiteralPath $setupFiles[0].FullName -Destination $ReleaseDirectory
Copy-Item -LiteralPath $fullPackage[0].FullName -Destination $ReleaseDirectory
if ($hasSmallUpdate) {
    Copy-Item -Path (Join-Path $OutputDirectory '*-delta.nupkg') -Destination $ReleaseDirectory
}
Copy-Item -LiteralPath $portableFiles[0].FullName -Destination $ReleaseDirectory
foreach ($manifestFile in $manifestFiles) {
    Copy-Item -LiteralPath $manifestFile.FullName -Destination $ReleaseDirectory
}
Copy-Item -LiteralPath $releaseIndexFiles[0].FullName -Destination $ReleaseDirectory

& (Join-Path $PSScriptRoot 'Assert-VelopackAssetReferences.ps1') `
    -ReleaseDirectory $ReleaseDirectory

$stagedSetup = Join-Path $ReleaseDirectory $setupFiles[0].Name
$setupSignature = Get-AuthenticodeSignature -LiteralPath $stagedSetup
if ($setupSignature.Status -ne [System.Management.Automation.SignatureStatus]::NotSigned) {
    throw "$($setupFiles[0].Name) Authenticode status must be NotSigned, " +
        "found $($setupSignature.Status)."
}

$checksumName = if ($RuntimeIdentifier -eq 'win-arm64') {
    'SHA256SUMS.win-arm64.txt'
}
else {
    'SHA256SUMS.txt'
}
$checksumPath = Join-Path $ReleaseDirectory $checksumName
$distributionFiles = @(Get-ChildItem -LiteralPath $ReleaseDirectory -File |
    Where-Object Name -ne $checksumName |
    Sort-Object Name)
$checksumLines = $distributionFiles | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    '{0}  {1}' -f $hash, $_.Name
}
$checksumLines -join [Environment]::NewLine |
    Set-Content -LiteralPath $checksumPath -Encoding utf8

$releaseFiles = @(
    Get-ChildItem -LiteralPath $ReleaseDirectory -File |
        Sort-Object Name |
        ForEach-Object {
            [ordered]@{
                name = $_.Name
                sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).
                    Hash.ToLowerInvariant()
                size = $_.Length
            }
        }
)
$verification = [ordered]@{
    schemaVersion = 1
    sourceSha = $headSha
    version = $projectVersion
    vpkVersion = $vpkVersionText
    authenticode = [ordered]@{
        file = $setupFiles[0].Name
        status = 'NotSigned'
    }
    innerAssembly = [ordered]@{
        path = 'MediaMatch.App.dll'
        productVersion = $mainAssemblyProductVersion
    }
    packaging = [ordered]@{
        packageOnlyFiles = @($packageOnlyPaths)
        excludedPublishFiles = @($packageExcludedPaths | Sort-Object)
    }
    files = $releaseFiles
    publishFiles = $publishFiles
    payloadFiles = $payloadFiles
}
if ($null -ne $architectureVerification) {
    $verification.runtimeIdentifier = $RuntimeIdentifier
    $verification.architecture = $architectureVerification
}
$verificationFileName = if ($RuntimeIdentifier -eq 'win-arm64') {
    'release-verification.win-arm64.json'
}
else {
    'release-verification.json'
}
$verification | ConvertTo-Json -Depth 8 |
    Set-Content -LiteralPath (Join-Path $ReleaseDirectory $verificationFileName) `
        -Encoding utf8

Get-ChildItem -LiteralPath $ReleaseDirectory -File |
    Sort-Object Name |
    ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        '{0}  {1}' -f $hash, $_.FullName
    }

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ExpectedDirectory,
    [Parameter(Mandatory)]
    [string]$DownloadedDirectory,
    [Parameter(Mandatory)]
    [string]$SourceSha,
    [Parameter(Mandatory)]
    [string]$Version,
    [string]$SummaryPath = $env:GITHUB_STEP_SUMMARY
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

foreach ($directory in @($ExpectedDirectory, $DownloadedDirectory)) {
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        throw "Required release directory not found: $directory"
    }
}

$expectedVerificationFiles = @(Get-ChildItem -LiteralPath $ExpectedDirectory -File |
    Where-Object Name -like 'release-verification*.json')
$downloadedVerificationFiles = @(Get-ChildItem -LiteralPath $DownloadedDirectory -File |
    Where-Object Name -like 'release-verification*.json')
if ($expectedVerificationFiles.Count -ne 1 -or
    $downloadedVerificationFiles.Count -ne 1 -or
    $downloadedVerificationFiles[0].Name -cne $expectedVerificationFiles[0].Name) {
    throw 'The build and downloaded release must each contain one matching ' +
        'release-verification manifest.'
}
$expectedVerificationPath = $expectedVerificationFiles[0].FullName
$downloadedVerificationPath = $downloadedVerificationFiles[0].FullName

$expectedVerification = Get-Content -LiteralPath $expectedVerificationPath -Raw |
    ConvertFrom-Json -ErrorAction Stop
$downloadedVerification = Get-Content -LiteralPath $downloadedVerificationPath -Raw |
    ConvertFrom-Json -ErrorAction Stop
if ($expectedVerification.schemaVersion -ne 1) {
    throw "Unsupported release verification schema: $($expectedVerification.schemaVersion)"
}
if ($expectedVerification.sourceSha -ne $SourceSha) {
    throw "Expected source SHA '$($expectedVerification.sourceSha)' does not equal '$SourceSha'."
}
if ($expectedVerification.version -ne $Version) {
    throw "Expected version '$($expectedVerification.version)' does not equal '$Version'."
}
$runtimeProperty = $expectedVerification.PSObject.Properties['runtimeIdentifier']
$runtimeIdentifier = if ($null -eq $runtimeProperty) {
    'win-x64'
}
else {
    [string]$runtimeProperty.Value
}
if ([string]::IsNullOrWhiteSpace($runtimeIdentifier)) {
    $runtimeIdentifier = 'win-x64'
}
if ($runtimeIdentifier -notin @('win-x64', 'win-arm64')) {
    throw "Unsupported release runtime identifier '$runtimeIdentifier'."
}
$expectedChannel = & (Join-Path $PSScriptRoot 'Get-WindowsVelopackChannel.ps1') `
    -Version $Version `
    -RuntimeIdentifier $runtimeIdentifier
$downloadedRuntimeProperty =
    $downloadedVerification.PSObject.Properties['runtimeIdentifier']
if ($null -ne $downloadedRuntimeProperty -and
    [string]$downloadedRuntimeProperty.Value -cne $runtimeIdentifier) {
    throw 'The downloaded release runtime identifier differs from the build manifest.'
}
if ($runtimeIdentifier -eq 'win-arm64' -and
    ([int64]$expectedVerification.architecture.publishPeFiles -le 0 -or
     [int64]$expectedVerification.architecture.packagePeFiles -le 0 -or
     [int64]$expectedVerification.architecture.portablePeFiles -le 0 -or
     [int64]$expectedVerification.architecture.outputPeFiles -le 0)) {
    throw 'The ARM64 release manifest is missing PE architecture scan evidence.'
}
if ($expectedVerification.authenticode.status -ne 'NotSigned' -or
    $downloadedVerification.authenticode.status -ne 'NotSigned') {
    throw 'The release verification must identify the installer as NotSigned.'
}
if ([string]::IsNullOrWhiteSpace($expectedVerification.authenticode.file) -or
    $downloadedVerification.authenticode.file -ne
        $expectedVerification.authenticode.file) {
    throw 'The downloaded release verification installer identity differs.'
}
if ($expectedVerification.innerAssembly.productVersion -ne "$Version+$SourceSha") {
    throw "Unexpected inner assembly ProductVersion: " +
        "'$($expectedVerification.innerAssembly.productVersion)'."
}
$expectedPackageOnlyFiles = @(
    'Media Match_ExecutionStub.exe',
    'sq.version',
    'Squirrel.exe'
)
if ((@($expectedVerification.packaging.packageOnlyFiles | Sort-Object) -join "`n") -ne
    (@($expectedPackageOnlyFiles | Sort-Object) -join "`n")) {
    throw 'The release manifest has an unexpected Velopack-added file set.'
}
$excludedPublishFiles = @($expectedVerification.packaging.excludedPublishFiles)
if (@($excludedPublishFiles | Where-Object {
    $_ -ne 'createdump.exe' -and
    -not $_.EndsWith('.pdb', [StringComparison]::OrdinalIgnoreCase)
}).Count -ne 0) {
    throw 'The release manifest excludes unexpected publish files from the nupkg.'
}
$expectedPayloadPaths = @(
    @($expectedVerification.publishFiles |
        Where-Object path -notin $excludedPublishFiles |
        ForEach-Object path) +
    @($expectedPackageOnlyFiles) |
        Sort-Object
)
if (($expectedPayloadPaths -join "`n") -ne
    (@($expectedVerification.payloadFiles | ForEach-Object path | Sort-Object) -join "`n")) {
    throw 'The nupkg payload manifest does not match the declared publish transformation.'
}
foreach ($publishFile in $expectedVerification.publishFiles) {
    if ($publishFile.path -in $excludedPublishFiles) {
        continue
    }
    $payloadFile = @($expectedVerification.payloadFiles |
        Where-Object path -eq $publishFile.path)
    if ($payloadFile.Count -ne 1 -or
        $payloadFile[0].sha256 -ne $publishFile.sha256 -or
        $payloadFile[0].size -ne $publishFile.size) {
        throw "The nupkg manifest differs from publish file $($publishFile.path)."
    }
}

$expectedVerificationHash =
    (Get-FileHash -LiteralPath $expectedVerificationPath -Algorithm SHA256).
        Hash.ToLowerInvariant()
$downloadedVerificationHash =
    (Get-FileHash -LiteralPath $downloadedVerificationPath -Algorithm SHA256).
        Hash.ToLowerInvariant()
if ($expectedVerificationHash -ne $downloadedVerificationHash) {
    throw "The downloaded $($expectedVerificationFiles[0].Name) differs from the build artifact."
}

$checksumName = if ($runtimeIdentifier -eq 'win-arm64') {
    'SHA256SUMS.win-arm64.txt'
}
else {
    'SHA256SUMS.txt'
}
$expectedChecksumPath = Join-Path $ExpectedDirectory $checksumName
$downloadedChecksumPath = Join-Path $DownloadedDirectory $checksumName
if (-not (Test-Path -LiteralPath $expectedChecksumPath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $downloadedChecksumPath -PathType Leaf)) {
    throw "The build and downloaded release must both contain $checksumName."
}
if ((Get-FileHash -LiteralPath $expectedChecksumPath -Algorithm SHA256).Hash -ne
    (Get-FileHash -LiteralPath $downloadedChecksumPath -Algorithm SHA256).Hash) {
    throw "The downloaded $checksumName differs from the build artifact."
}

$expectedNames = @($expectedVerification.files | ForEach-Object name)
$expectedNames += $expectedVerificationFiles[0].Name
$expectedNames = @($expectedNames | Sort-Object)
if (@($expectedNames | Select-Object -Unique).Count -ne $expectedNames.Count) {
    throw "$($expectedVerificationFiles[0].Name) contains duplicate release asset names."
}
$actualExpectedNames = @(Get-ChildItem -LiteralPath $ExpectedDirectory -File |
    ForEach-Object Name |
    Sort-Object)
if (($actualExpectedNames -join "`n") -ne ($expectedNames -join "`n")) {
    throw "Expected asset set differs from $($expectedVerificationFiles[0].Name). Found: $(
        $actualExpectedNames -join ', ')."
}
$downloadedNames = @(Get-ChildItem -LiteralPath $DownloadedDirectory -File |
    ForEach-Object Name |
    Sort-Object)
$unexpectedNames = @($downloadedNames | Where-Object { $_ -notin $expectedNames })
$missingNames = @($expectedNames | Where-Object { $_ -notin $downloadedNames })
if ($unexpectedNames.Count -ne 0 -or $missingNames.Count -ne 0) {
    throw "Downloaded asset set differs. Missing: $($missingNames -join ', '); " +
        "unexpected: $($unexpectedNames -join ', ')."
}

& (Join-Path $PSScriptRoot 'Assert-VelopackAssetReferences.ps1') `
    -ReleaseDirectory $ExpectedDirectory
& (Join-Path $PSScriptRoot 'Assert-VelopackAssetReferences.ps1') `
    -ReleaseDirectory $DownloadedDirectory

$summaryRows = [System.Collections.Generic.List[string]]::new()
foreach ($record in $expectedVerification.files) {
    $expectedPath = Join-Path $ExpectedDirectory $record.name
    $downloadedPath = Join-Path $DownloadedDirectory $record.name
    if (-not (Test-Path -LiteralPath $expectedPath -PathType Leaf)) {
        throw "Expected release is missing $($record.name)."
    }
    if (-not (Test-Path -LiteralPath $downloadedPath -PathType Leaf)) {
        throw "Downloaded release is missing $($record.name)."
    }
    $expectedHash = (Get-FileHash -LiteralPath $expectedPath -Algorithm SHA256).
        Hash.ToLowerInvariant()
    $expectedSize = (Get-Item -LiteralPath $expectedPath).Length
    $actualHash = (Get-FileHash -LiteralPath $downloadedPath -Algorithm SHA256).
        Hash.ToLowerInvariant()
    $actualSize = (Get-Item -LiteralPath $downloadedPath).Length
    if ($expectedHash -ne $record.sha256 -or $expectedSize -ne $record.size) {
        throw "$($record.name) differs from $($expectedVerificationFiles[0].Name) " +
            'in the expected directory.'
    }
    if ($actualHash -ne $record.sha256) {
        throw "$($record.name) SHA-256 differs from $($expectedVerificationFiles[0].Name)."
    }
    if ($actualSize -ne $record.size) {
        throw "$($record.name) size differs from $($expectedVerificationFiles[0].Name)."
    }
    $summaryRows.Add(
        "| ``$($record.name)`` | $actualSize | ``$actualHash`` | Match |")
}

$checksumEntries = [ordered]@{}
foreach ($line in Get-Content -LiteralPath $downloadedChecksumPath) {
    if ($line -notmatch '^([0-9a-fA-F]{64})\s{2}(.+)$') {
        throw "Invalid $checksumName line: $line"
    }
    if ($checksumEntries.Contains($Matches[2])) {
        throw "$checksumName contains duplicate entry: $($Matches[2])"
    }
    $checksumEntries[$Matches[2]] = $Matches[1].ToLowerInvariant()
}
$checksummedNames = @($checksumEntries.Keys | Sort-Object)
$expectedChecksummedNames = @(
    $expectedVerification.files |
        Where-Object name -notin @($checksumName) |
        ForEach-Object name |
        Sort-Object
)
if (($checksummedNames -join "`n") -ne ($expectedChecksummedNames -join "`n")) {
    throw "$checksumName does not cover the expected release assets."
}
foreach ($name in $checksummedNames) {
    $actualHash = (Get-FileHash -LiteralPath (Join-Path $DownloadedDirectory $name) `
        -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $checksumEntries[$name]) {
        throw "$checksumName hash for $name does not match the downloaded asset."
    }
}

$setupName = $expectedVerification.authenticode.file
$setupPath = Join-Path $DownloadedDirectory $setupName
$signature = Get-AuthenticodeSignature -LiteralPath $setupPath
if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::NotSigned) {
    throw "Downloaded $setupName Authenticode status is $($signature.Status), expected NotSigned."
}

$fullPackage = @(Get-ChildItem -LiteralPath $DownloadedDirectory -File |
    Where-Object Name -like '*-full.nupkg')
if ($fullPackage.Count -ne 1) {
    throw "Expected one downloaded full nupkg, found $($fullPackage.Count)."
}
if ($runtimeIdentifier -eq 'win-arm64') {
    & (Join-Path $PSScriptRoot 'Assert-WindowsPeArchitecture.ps1') `
        -Directory $DownloadedDirectory `
        -RuntimeIdentifier $runtimeIdentifier | Out-Null

    $portablePackages = @(Get-ChildItem -LiteralPath $DownloadedDirectory -File `
        -Filter '*-Portable.zip')
    if ($portablePackages.Count -ne 1) {
        throw "Expected one downloaded portable ZIP, found $($portablePackages.Count)."
    }
    $portableExtractDirectory = Join-Path ([System.IO.Path]::GetTempPath()) (
        'mediamatch-portable-' + [guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Path $portableExtractDirectory -Force | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory(
            $portablePackages[0].FullName,
            $portableExtractDirectory)
        & (Join-Path $PSScriptRoot 'Assert-WindowsPeArchitecture.ps1') `
            -Directory $portableExtractDirectory `
            -RuntimeIdentifier $runtimeIdentifier | Out-Null
    }
    finally {
        if (Test-Path -LiteralPath $portableExtractDirectory) {
            Remove-Item -LiteralPath $portableExtractDirectory -Recurse -Force
        }
    }
}

$extractDirectory = Join-Path ([System.IO.Path]::GetTempPath()) (
    'mediamatch-release-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $extractDirectory -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory(
        $fullPackage[0].FullName,
        $extractDirectory)

    $appRoot = Join-Path $extractDirectory 'lib\app'
    if (-not (Test-Path -LiteralPath $appRoot -PathType Container)) {
        throw 'The full nupkg does not contain the expected lib\app payload.'
    }
    if ($runtimeIdentifier -eq 'win-arm64') {
        & (Join-Path $PSScriptRoot 'Assert-WindowsPeArchitecture.ps1') `
            -Directory $appRoot `
            -RuntimeIdentifier $runtimeIdentifier | Out-Null
    }
    $payloadFiles = @(Get-ChildItem -LiteralPath $appRoot -File -Recurse)
    $expectedPayloadPaths = @($expectedVerification.payloadFiles |
        ForEach-Object path |
        Sort-Object)
    $actualPayloadPaths = @($payloadFiles |
        ForEach-Object {
            [System.IO.Path]::GetRelativePath($appRoot, $_.FullName).Replace('\', '/')
        } |
        Sort-Object)
    if (($expectedPayloadPaths -join "`n") -ne ($actualPayloadPaths -join "`n")) {
        throw 'The nupkg payload file list differs from the build publish manifest.'
    }

    foreach ($record in $expectedVerification.payloadFiles) {
        $payloadPath = Join-Path $appRoot $record.path.Replace('/', '\')
        $actualHash = (Get-FileHash -LiteralPath $payloadPath -Algorithm SHA256).
            Hash.ToLowerInvariant()
        $actualSize = (Get-Item -LiteralPath $payloadPath).Length
        if ($actualHash -ne $record.sha256 -or $actualSize -ne $record.size) {
            throw "Nupkg payload $($record.path) differs from the build publish manifest."
        }
    }

    $sqVersionPath = Join-Path $appRoot 'sq.version'
    try {
        $sqVersion = [xml](Get-Content -LiteralPath $sqVersionPath -Raw -ErrorAction Stop)
    }
    catch {
        throw "sq.version is not valid XML: $($_.Exception.Message)"
    }
    $channelNode = $sqVersion.SelectSingleNode(
        "/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='channel']")
    $actualChannel = if ($null -eq $channelNode) { '' } else { $channelNode.InnerText.Trim() }
    if ([string]::IsNullOrWhiteSpace($actualChannel)) {
        throw 'sq.version is missing the required package/metadata/channel element.'
    }
    if ($actualChannel -cne $expectedChannel) {
        throw "sq.version channel '$actualChannel' does not equal expected '$expectedChannel'."
    }

    $innerAssemblyPath = Join-Path $appRoot 'MediaMatch.App.dll'
    $innerProductVersion =
        [Diagnostics.FileVersionInfo]::GetVersionInfo($innerAssemblyPath).ProductVersion
    if ($innerProductVersion -ne "$Version+$SourceSha") {
        throw "Nupkg MediaMatch.App.dll ProductVersion '$innerProductVersion' is invalid."
    }
}
finally {
    if (Test-Path -LiteralPath $extractDirectory) {
        Remove-Item -LiteralPath $extractDirectory -Recurse -Force
    }
}

if (-not [string]::IsNullOrWhiteSpace($SummaryPath)) {
    @(
        '## Windows release round-trip verification'
        ''
        "| Source SHA | Version | Installer |"
        "| --- | --- | --- |"
        "| ``$SourceSha`` | ``$Version`` | NotSigned |"
        ''
        '| Asset | Bytes | SHA-256 | Result |'
        '| --- | ---: | --- | --- |'
        $summaryRows
        ''
        "All $($summaryRows.Count) downloaded files match the build manifest; the nupkg payload " +
            'matches the publish manifest.'
    ) -join [Environment]::NewLine |
        Add-Content -LiteralPath $SummaryPath
}

Write-Output "Verified $($summaryRows.Count) release assets and $(
    $expectedVerification.payloadFiles.Count) nupkg payload files."

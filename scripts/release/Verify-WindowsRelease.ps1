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

$expectedVerificationPath = Join-Path $ExpectedDirectory 'release-verification.json'
$downloadedVerificationPath = Join-Path $DownloadedDirectory 'release-verification.json'
if (-not (Test-Path -LiteralPath $expectedVerificationPath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $downloadedVerificationPath -PathType Leaf)) {
    throw 'The build and downloaded release must both contain release-verification.json.'
}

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
if ($expectedVerification.authenticode.status -ne 'NotSigned' -or
    $downloadedVerification.authenticode.status -ne 'NotSigned') {
    throw 'The release verification must identify Setup.exe as NotSigned.'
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
    throw 'The downloaded release-verification.json differs from the build artifact.'
}

$expectedChecksumPath = Join-Path $ExpectedDirectory 'SHA256SUMS.txt'
$downloadedChecksumPath = Join-Path $DownloadedDirectory 'SHA256SUMS.txt'
if (-not (Test-Path -LiteralPath $expectedChecksumPath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $downloadedChecksumPath -PathType Leaf)) {
    throw 'The build and downloaded release must both contain SHA256SUMS.txt.'
}
if ((Get-FileHash -LiteralPath $expectedChecksumPath -Algorithm SHA256).Hash -ne
    (Get-FileHash -LiteralPath $downloadedChecksumPath -Algorithm SHA256).Hash) {
    throw 'The downloaded SHA256SUMS.txt differs from the build artifact.'
}

$expectedNames = @($expectedVerification.files | ForEach-Object name)
$expectedNames += 'release-verification.json'
$downloadedNames = @(Get-ChildItem -LiteralPath $DownloadedDirectory -File |
    ForEach-Object Name)
$unexpectedNames = @($downloadedNames | Where-Object { $_ -notin $expectedNames })
$missingNames = @($expectedNames | Where-Object { $_ -notin $downloadedNames })
if ($unexpectedNames.Count -ne 0 -or $missingNames.Count -ne 0) {
    throw "Downloaded asset set differs. Missing: $($missingNames -join ', '); " +
        "unexpected: $($unexpectedNames -join ', ')."
}

$summaryRows = [System.Collections.Generic.List[string]]::new()
foreach ($record in $expectedVerification.files) {
    $downloadedPath = Join-Path $DownloadedDirectory $record.name
    if (-not (Test-Path -LiteralPath $downloadedPath -PathType Leaf)) {
        throw "Downloaded release is missing $($record.name)."
    }
    $actualHash = (Get-FileHash -LiteralPath $downloadedPath -Algorithm SHA256).
        Hash.ToLowerInvariant()
    $actualSize = (Get-Item -LiteralPath $downloadedPath).Length
    if ($actualHash -ne $record.sha256) {
        throw "$($record.name) SHA-256 differs from release-verification.json."
    }
    if ($actualSize -ne $record.size) {
        throw "$($record.name) size differs from release-verification.json."
    }
    $summaryRows.Add(
        "| ``$($record.name)`` | $actualSize | ``$actualHash`` | Match |")
}

$checksumEntries = [ordered]@{}
foreach ($line in Get-Content -LiteralPath $downloadedChecksumPath) {
    if ($line -notmatch '^([0-9a-fA-F]{64})\s{2}(.+)$') {
        throw "Invalid SHA256SUMS.txt line: $line"
    }
    $checksumEntries[$Matches[2]] = $Matches[1].ToLowerInvariant()
}
$checksummedNames = @($checksumEntries.Keys | Sort-Object)
$expectedChecksummedNames = @(
    $expectedVerification.files |
        Where-Object name -notin @('SHA256SUMS.txt') |
        ForEach-Object name |
        Sort-Object
)
if (($checksummedNames -join "`n") -ne ($expectedChecksummedNames -join "`n")) {
    throw 'SHA256SUMS.txt does not cover the expected release assets.'
}
foreach ($name in $checksummedNames) {
    $actualHash = (Get-FileHash -LiteralPath (Join-Path $DownloadedDirectory $name) `
        -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $checksumEntries[$name]) {
        throw "SHA256SUMS.txt hash for $name does not match the downloaded asset."
    }
}

$setupPath = Join-Path $DownloadedDirectory 'Setup.exe'
$signature = Get-AuthenticodeSignature -LiteralPath $setupPath
if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::NotSigned) {
    throw "Downloaded Setup.exe Authenticode status is $($signature.Status), expected NotSigned."
}

$fullPackage = @(Get-ChildItem -LiteralPath $DownloadedDirectory -File |
    Where-Object Name -like '*-full.nupkg')
if ($fullPackage.Count -ne 1) {
    throw "Expected one downloaded full nupkg, found $($fullPackage.Count)."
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
        "| Source SHA | Version | Setup.exe |"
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

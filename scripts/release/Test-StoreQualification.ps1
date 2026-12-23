[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Upload,

    [Parameter(Mandatory)]
    [string]$Evidence,

    [Parameter(Mandatory)]
    [string]$BuildEvidence,

    [Parameter(Mandatory)]
    [string]$ExpectedBundle,

    [Parameter(Mandatory)]
    [string]$ExpectedPackageName,

    [Parameter(Mandatory)]
    [string]$ExpectedDisplayName,

    [Parameter(Mandatory)]
    [string]$ExpectedPublisher,

    [Parameter(Mandatory)]
    [string]$ExpectedPublisherDisplayName,

    [Parameter(Mandatory)]
    [string]$ExpectedPackageFamilyName,

    [Parameter(Mandatory)]
    [string]$ExpectedVersion,

    [Parameter(Mandatory)]
    [string]$ExpectedSourceCommit,

    [Parameter(Mandatory)]
    [string]$ExpectedBuildRun,

    [Parameter(Mandatory)]
    [string]$ExpectedStoreId,

    [Parameter(Mandatory)]
    [string]$ExpectedX64Package,

    [Parameter(Mandatory)]
    [string]$ExpectedArm64Package,

    [Parameter(Mandatory)]
    [string]$ExpectedX64Symbols,

    [Parameter(Mandatory)]
    [string]$ExpectedArm64Symbols,

    [Parameter(Mandatory)]
    [string]$SignToolPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem
. (Join-Path $PSScriptRoot 'Assert-StoreSignedPackage.ps1')

function Read-ZipEntryText {
    param(
        [Parameter(Mandatory)]
        [System.IO.Compression.ZipArchive]$Archive,

        [Parameter(Mandatory)]
        [string]$Name
    )

    $entry = $Archive.GetEntry($Name)
    if (-not $entry -or $entry.Length -eq 0) {
        throw "Missing or empty package entry: $Name"
    }
    if ($entry.Length -gt 2MB) {
        throw "Package manifest is too large to validate safely: $Name"
    }

    $stream = $entry.Open()
    try {
        $reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8, $true)
        try {
            return $reader.ReadToEnd()
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function ConvertTo-SecureXml {
    param([Parameter(Mandatory)][string]$Text)

    $settings = [System.Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [System.Xml.XmlReader]::Create([System.IO.StringReader]::new($Text), $settings)
    try {
        $document = [System.Xml.XmlDocument]::new()
        $document.XmlResolver = $null
        $document.Load($reader)
        return $document
    }
    finally {
        $reader.Dispose()
    }
}

function Get-Sha256FromStream {
    param([Parameter(Mandatory)][System.IO.Stream]$Stream)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return [Convert]::ToHexString($sha.ComputeHash($Stream))
    }
    finally {
        $sha.Dispose()
    }
}

function Resolve-RequiredFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Description
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Description is missing or is not a file: $Path"
    }
    return (Resolve-Path -LiteralPath $Path).Path
}

function Resolve-EvidencePath {
    param(
        [Parameter(Mandatory)][string]$EvidenceRoot,
        [Parameter(Mandatory)][string]$RelativePath,
        [Parameter(Mandatory)][string]$Description
    )

    if ([System.IO.Path]::IsPathRooted($RelativePath) -or
        $RelativePath -match '(^|[\\/])\.\.([\\/]|$)') {
        throw "$Description path must be relative to the evidence file."
    }
    $candidatePath = [System.IO.Path]::GetFullPath((Join-Path $EvidenceRoot $RelativePath))
    if (-not (Test-Path -LiteralPath $candidatePath -PathType Leaf)) {
        throw "$Description is missing or outside the evidence directory: $RelativePath"
    }
    $fullPath = (Resolve-Path -LiteralPath $candidatePath).Path
    $resolvedRoot = (Resolve-Path -LiteralPath $EvidenceRoot).Path
    $rootPrefix = $resolvedRoot.TrimEnd('\', '/') +
        [System.IO.Path]::DirectorySeparatorChar
    if (-not $fullPath.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Description is missing or outside the evidence directory: $RelativePath"
    }
    return $fullPath
}

function Assert-PackageManifest {
    param(
        [Parameter(Mandatory)][string]$PackagePath,
        [Parameter(Mandatory)][string]$Architecture
    )

    $packageArchive = [System.IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        if ($packageArchive.GetEntry('AppxSignature.p7x')) {
            throw "$Architecture package is signed; only the unsigned Store upload may be qualified."
        }

        $manifest = ConvertTo-SecureXml (Read-ZipEntryText -Archive $packageArchive -Name 'AppxManifest.xml')
        $identity = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Identity']")
        if (-not $identity -or
            $identity.GetAttribute('Name') -cne $ExpectedPackageName -or
            $identity.GetAttribute('Publisher') -cne $ExpectedPublisher -or
            $identity.GetAttribute('Version') -cne $ExpectedVersion -or
            $identity.GetAttribute('ProcessorArchitecture') -cne $Architecture) {
            throw "$Architecture inner package identity or architecture does not match the required values."
        }
        $displayName = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='DisplayName']")
        $visualDisplayName = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']/*[local-name()='VisualElements']")
        if (-not $displayName -or $displayName.InnerText -cne $ExpectedDisplayName -or
            -not $visualDisplayName -or $visualDisplayName.GetAttribute('DisplayName') -cne $ExpectedDisplayName) {
            throw "$Architecture inner package display name does not match the exact reserved display name."
        }
    }
    finally {
        $packageArchive.Dispose()
    }
}

if ([System.IO.Path]::GetExtension($Upload) -cne '.msixupload') {
    throw 'Upload must be the exact .msixupload file being qualified.'
}
if ([string]::IsNullOrWhiteSpace($ExpectedPackageName) -or
    $ExpectedPackageName -in @('MediaMatch.StoreIdentityPending', 'MightyB.PodWin') -or
    $ExpectedPackageName -match '(?i)podwin') {
    throw 'ExpectedPackageName must be the exact reserved MediaMatch product identity, not a placeholder.'
}
if ($ExpectedPublisher -cnotmatch '\ACN=[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z') {
    throw 'ExpectedPublisher must be the exact Partner Center Publisher in CN=<GUID> form.'
}
if ([string]::IsNullOrWhiteSpace($ExpectedPublisherDisplayName) -or
    $ExpectedPublisherDisplayName -match '(?i)podwin') {
    throw 'ExpectedPublisherDisplayName is required and must come from the MediaMatch reservation.'
}
if ([string]::IsNullOrWhiteSpace($ExpectedDisplayName) -or
    $ExpectedDisplayName -match '(?i)identitypending|podwin') {
    throw 'ExpectedDisplayName is required and must be the exact reserved MediaMatch display name.'
}
if ($ExpectedPackageFamilyName -cnotmatch '\A[A-Za-z0-9.-]+_[a-z0-9]{13}\z' -or
    -not $ExpectedPackageFamilyName.StartsWith("$ExpectedPackageName`_", [StringComparison]::Ordinal)) {
    throw 'ExpectedPackageFamilyName must be the exact MediaMatch family name from the reserved identity.'
}
if ($ExpectedPackageFamilyName -like 'MightyB.PodWin_*') {
    throw 'PodWin product identity cannot be used for MediaMatch.'
}
if ($ExpectedVersion -notmatch '\A[1-9][0-9]*\.[0-9]+\.[0-9]+\.0\z') {
    throw 'ExpectedVersion must be the exact reserved four-part version with Revision 0.'
}
foreach ($packagePath in @($ExpectedX64Package, $ExpectedArm64Package)) {
    if ([System.IO.Path]::GetExtension($packagePath) -cne '.msix') {
        throw 'Expected x64 and ARM64 package inputs must be the exact .msix files included in the bundle.'
    }
}
foreach ($symbolPath in @($ExpectedX64Symbols, $ExpectedArm64Symbols)) {
    if ([System.IO.Path]::GetExtension($symbolPath) -cne '.appxsym') {
        throw 'Expected x64 and ARM64 symbol inputs must be the exact .appxsym files included in the upload.'
    }
}
if ($ExpectedSourceCommit -notmatch '\A[0-9a-fA-F]{40}\z' -or
    [string]::IsNullOrWhiteSpace($ExpectedBuildRun)) {
    throw 'ExpectedSourceCommit and ExpectedBuildRun are required to bind evidence to a source and build.'
}
if ($ExpectedStoreId -notmatch '\A[A-Za-z0-9]{12}\z') {
    throw 'ExpectedStoreId must be the exact 12-character Store product ID.'
}

$uploadPath = Resolve-RequiredFile -Path $Upload -Description 'MSIX upload'
$evidencePath = Resolve-RequiredFile -Path $Evidence -Description 'Qualification evidence'
$buildEvidencePath = Resolve-RequiredFile -Path $BuildEvidence -Description 'Store build evidence'
$expectedBundlePath = Resolve-RequiredFile -Path $ExpectedBundle -Description 'Expected bundle'
$expectedPackages = @{
    x64 = Resolve-RequiredFile -Path $ExpectedX64Package -Description 'Expected x64 package'
    arm64 = Resolve-RequiredFile -Path $ExpectedArm64Package -Description 'Expected ARM64 package'
}
$expectedSymbols = @{
    x64 = Resolve-RequiredFile -Path $ExpectedX64Symbols -Description 'Expected x64 symbols'
    arm64 = Resolve-RequiredFile -Path $ExpectedArm64Symbols -Description 'Expected ARM64 symbols'
}
$evidenceRoot = [System.IO.Path]::GetDirectoryName($evidencePath)

$uploadHash = (Get-FileHash -LiteralPath $uploadPath -Algorithm SHA256).Hash
$bundleHash = (Get-FileHash -LiteralPath $expectedBundlePath -Algorithm SHA256).Hash
$expectedPackageHashes = @{
    x64 = (Get-FileHash -LiteralPath $expectedPackages.x64 -Algorithm SHA256).Hash
    arm64 = (Get-FileHash -LiteralPath $expectedPackages.arm64 -Algorithm SHA256).Hash
}

try {
    $buildEvidenceData = Get-Content -LiteralPath $buildEvidencePath -Raw | ConvertFrom-Json -ErrorAction Stop
}
catch {
    throw "Store build evidence is missing or invalid JSON: $buildEvidencePath"
}
foreach ($field in @(
    'SourceSha', 'RunId', 'SourceDirty', 'LocalValidation', 'PackageName', 'DisplayName', 'Publisher',
    'PublisherDisplayName', 'Version', 'PackageFamilyNameOwnerSupplied', 'StoreIdOwnerSupplied', 'Files'
)) {
    if ($null -eq $buildEvidenceData.$field) {
        throw "Store build evidence is missing required field: $field"
    }
}
if ($buildEvidenceData.SourceSha -cne $ExpectedSourceCommit -or
    $buildEvidenceData.RunId -cne $ExpectedBuildRun -or
    $buildEvidenceData.SourceDirty -ne $false -or
    $buildEvidenceData.LocalValidation -ne $false -or
    $buildEvidenceData.PackageName -cne $ExpectedPackageName -or
    $buildEvidenceData.DisplayName -cne $ExpectedDisplayName -or
    $buildEvidenceData.Publisher -cne $ExpectedPublisher -or
    $buildEvidenceData.PublisherDisplayName -cne $ExpectedPublisherDisplayName -or
    $buildEvidenceData.Version -cne $ExpectedVersion -or
    $buildEvidenceData.PackageFamilyNameOwnerSupplied -cne $ExpectedPackageFamilyName -or
    $buildEvidenceData.StoreIdOwnerSupplied -cne $ExpectedStoreId) {
    throw 'Store build evidence does not match the reserved identity, source commit, or exact build run.'
}
if ($buildEvidenceData.Files -isnot [System.Array] -or $buildEvidenceData.Files.Count -ne 6) {
    throw 'Store build evidence must list exactly the two packages, two symbol files, bundle, and upload.'
}
$buildFiles = @{}
foreach ($file in $buildEvidenceData.Files) {
    if ([string]::IsNullOrWhiteSpace([string]$file.Name) -or
        $file.Sha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or
        $buildFiles.ContainsKey([string]$file.Name)) {
        throw 'Store build evidence contains a missing or duplicate file name or invalid SHA-256.'
    }
    $buildFiles[[string]$file.Name] = [string]$file.Sha256
}
$expectedBuildFiles = [ordered]@{}
$expectedBuildFiles[[System.IO.Path]::GetFileName($uploadPath)] = $uploadHash
$expectedBuildFiles[[System.IO.Path]::GetFileName($expectedBundlePath)] = $bundleHash
$expectedBuildFiles[[System.IO.Path]::GetFileName($expectedPackages.x64)] = $expectedPackageHashes.x64
$expectedBuildFiles[[System.IO.Path]::GetFileName($expectedPackages.arm64)] = $expectedPackageHashes.arm64
$expectedBuildFiles[[System.IO.Path]::GetFileName($expectedSymbols.x64)] =
    (Get-FileHash -LiteralPath $expectedSymbols.x64 -Algorithm SHA256).Hash
$expectedBuildFiles[[System.IO.Path]::GetFileName($expectedSymbols.arm64)] =
    (Get-FileHash -LiteralPath $expectedSymbols.arm64 -Algorithm SHA256).Hash
if ($expectedBuildFiles.Count -ne 6) {
    throw 'Store build artifacts must have distinct filenames for upload, bundle, packages and symbols.'
}
foreach ($name in $expectedBuildFiles.Keys) {
    if (-not $buildFiles.ContainsKey($name) -or $buildFiles[$name] -ine $expectedBuildFiles[$name]) {
        throw "Store build evidence is missing or has a stale hash for artifact: $name"
    }
}

$uploadArchive = [System.IO.Compression.ZipFile]::OpenRead($uploadPath)
try {
    $uploadEntries = @($uploadArchive.Entries | Where-Object { -not [string]::IsNullOrEmpty($_.Name) })
    $bundles = @($uploadEntries | Where-Object { [System.IO.Path]::GetExtension($_.Name) -ceq '.msixbundle' })
    $symbols = @($uploadEntries | Where-Object { [System.IO.Path]::GetExtension($_.Name) -ceq '.appxsym' })
    if ($bundles.Count -ne 1 -or $symbols.Count -ne 2 -or $uploadEntries.Count -ne 3) {
        throw 'The .msixupload must contain exactly one MSIX bundle and the two build-matched .appxsym files.'
    }
    if (@($uploadEntries | Where-Object { $_.FullName -match '[/\\]' }).Count -ne 0) {
        throw 'All .msixupload files must be at the archive root.'
    }

    $bundleStream = $bundles[0].Open()
    try {
        $embeddedBundleHash = Get-Sha256FromStream -Stream $bundleStream
    }
    finally {
        $bundleStream.Dispose()
    }
    if ($embeddedBundleHash -ine $bundleHash) {
        throw 'The bundle inside the upload is not byte-for-byte identical to the bundle build artifact.'
    }

    foreach ($architecture in @('x64', 'arm64')) {
        $symbolFile = $expectedSymbols[$architecture]
        $symbolEntry = $uploadArchive.GetEntry([System.IO.Path]::GetFileName($symbolFile))
        if (-not $symbolEntry) {
            throw "$architecture symbol file is missing from the .msixupload."
        }
        $symbolStream = $symbolEntry.Open()
        try {
            $symbolHash = Get-Sha256FromStream -Stream $symbolStream
        }
        finally {
            $symbolStream.Dispose()
        }
        $expectedSymbolHash = (Get-FileHash -LiteralPath $symbolFile -Algorithm SHA256).Hash
        if ($symbolHash -ine $expectedSymbolHash) {
            throw "$architecture symbol file in the upload differs from its build artifact."
        }
    }
}
finally {
    $uploadArchive.Dispose()
}

$bundleArchive = [System.IO.Compression.ZipFile]::OpenRead($expectedBundlePath)
try {
    if ($bundleArchive.GetEntry('AppxSignature.p7x')) {
        throw 'The Store bundle must be unsigned. Only separate WACK input copies may be test-signed.'
    }
    $bundleManifestText = Read-ZipEntryText -Archive $bundleArchive -Name 'AppxMetadata/AppxBundleManifest.xml'
    $bundleManifest = ConvertTo-SecureXml $bundleManifestText
    $bundleIdentity = $bundleManifest.SelectSingleNode("/*[local-name()='Bundle']/*[local-name()='Identity']")
    if (-not $bundleIdentity -or
        $bundleIdentity.GetAttribute('Name') -cne $ExpectedPackageName -or
        $bundleIdentity.GetAttribute('Publisher') -cne $ExpectedPublisher -or
        $bundleIdentity.GetAttribute('Version') -cne $ExpectedVersion) {
        throw 'The bundle identity does not match the explicit MediaMatch reservation.'
    }

    $packageNodes = @($bundleManifest.SelectNodes("/*[local-name()='Bundle']/*[local-name()='Packages']/*[local-name()='Package']"))
    if ($packageNodes.Count -ne 2) {
        throw "The bundle must contain exactly the x64 and ARM64 application packages; found $($packageNodes.Count)."
    }
    $bundlePackages = @{}
    foreach ($node in $packageNodes) {
        $architecture = $node.GetAttribute('Architecture')
        $fileName = $node.GetAttribute('FileName')
        if ($architecture -notin @('x64', 'arm64') -or $bundlePackages.ContainsKey($architecture)) {
            throw "Bundle contains a missing, duplicate, or unsupported application architecture: $architecture."
        }
        if ($node.GetAttribute('Type') -cne 'application') {
            throw "The bundle entry for $architecture must be an application package."
        }
        if ([string]::IsNullOrWhiteSpace($fileName) -or
            [System.IO.Path]::GetFileName($fileName) -cne $fileName -or
            $node.GetAttribute('Version') -cne $ExpectedVersion) {
            throw "Bundle package filename or version is invalid for $architecture."
        }
        $bundlePackages[$architecture] = $fileName
    }
    if (-not $bundlePackages.ContainsKey('x64') -or -not $bundlePackages.ContainsKey('arm64')) {
        throw 'The upload must contain exactly one x64 and one ARM64 application package.'
    }

    $embeddedPackageEntries = @($bundleArchive.Entries | Where-Object {
        [System.IO.Path]::GetExtension($_.Name) -in @('.msix', '.appx')
    })
    if ($embeddedPackageEntries.Count -ne 2) {
        throw 'The bundle contains an unlisted or missing app package.'
    }

    $uploadedPackageHashes = @{}
    foreach ($architecture in @('x64', 'arm64')) {
        $fileName = $bundlePackages[$architecture]
        $entry = $bundleArchive.GetEntry($fileName)
        if (-not $entry) {
            throw "Bundle manifest package is missing from the bundle: $fileName"
        }
        $expectedHash = (Get-FileHash -LiteralPath $expectedPackages[$architecture] -Algorithm SHA256).Hash
        $packageStream = $entry.Open()
        try {
            $actualHash = Get-Sha256FromStream -Stream $packageStream
        }
        finally {
            $packageStream.Dispose()
        }
        if ($actualHash -ine $expectedHash) {
            throw "$architecture package in the upload is not byte-for-byte identical to the expected package."
        }

        Assert-PackageManifest -PackagePath $expectedPackages[$architecture] -Architecture $architecture
        $uploadedPackageHashes[$architecture] = $actualHash
    }
}
finally {
    $bundleArchive.Dispose()
}

$validatorPath = Join-Path $PSScriptRoot 'Test-StorePayload.ps1'
foreach ($architecture in @('x64', 'arm64')) {
    $validatorArguments = @{
        Package = $expectedPackages[$architecture]
        Architecture = $architecture
        ExpectedPackageName = $ExpectedPackageName
        ExpectedDisplayName = $ExpectedDisplayName
        ExpectedPublisher = $ExpectedPublisher
        ExpectedPublisherDisplayName = $ExpectedPublisherDisplayName
        ExpectedVersion = $ExpectedVersion
    }
    & $validatorPath @validatorArguments | Out-Null
}

try {
    $evidenceData = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json -ErrorAction Stop
}
catch {
    throw "Qualification evidence is missing or invalid JSON: $evidencePath"
}
foreach ($field in @('SourceCommit', 'BuildRun', 'StoreId', 'PackageFamilyName', 'PackageVersion', 'UploadSha256', 'Targets')) {
    if ($null -eq $evidenceData.$field) {
        throw "Qualification evidence is missing required field: $field"
    }
}
if ($evidenceData.SourceCommit -cne $ExpectedSourceCommit -or
    $evidenceData.BuildRun -cne $ExpectedBuildRun -or
    $evidenceData.StoreId -cne $ExpectedStoreId -or
    $evidenceData.PackageFamilyName -cne $ExpectedPackageFamilyName -or
    $evidenceData.PackageVersion -cne $ExpectedVersion -or
    $evidenceData.UploadSha256 -ine $uploadHash) {
    throw 'Qualification evidence is stale or does not match the exact upload, build run, source, or identity.'
}
if ($evidenceData.Targets -isnot [System.Array] -or $evidenceData.Targets.Count -ne 2) {
    throw 'Qualification evidence must contain exactly one target record for x64 and ARM64.'
}

$seenArchitectures = @{}
foreach ($target in $evidenceData.Targets) {
    foreach ($field in @(
        'Architecture', 'HostArchitecture', 'ProcessArchitecture', 'PackageFamilyName',
        'PackageFullName', 'PackageVersion', 'UploadPackageSha256', 'WackInputPackage',
        'WackInputPackageSha256', 'InstalledPackageSha256', 'InstallVerified',
        'FirstLaunchPassed', 'WindowDpiAwareness', 'WackVersion', 'WackExitCode', 'WackReport', 'WackReportSha256', 'Checks', 'Findings',
        'WackOverallResult', 'WackReportVersion', 'WackPackageName', 'WackPackageVersion',
        'WackDisplayName', 'WackPublisherDisplayName', 'WackPartialRun', 'WackToolsetArchitecture',
        'WackOperatingSystem', 'WackOperatingSystemVersion', 'WackReportGenerated'
    )) {
        if ($null -eq $target.$field) {
            throw "Target evidence is missing required field: $field"
        }
    }

    $architecture = [string]$target.Architecture
    if ($architecture -notin @('x64', 'arm64') -or $seenArchitectures.ContainsKey($architecture)) {
        throw "Target evidence contains an unsupported or duplicate architecture: $architecture."
    }
    $seenArchitectures[$architecture] = $true
    if ($target.HostArchitecture -cne $architecture -or $target.ProcessArchitecture -cne $architecture) {
        throw "$architecture evidence does not prove native execution on a $architecture host."
    }
    if ($target.WindowDpiAwareness -isnot [string] -or $target.WindowDpiAwareness -cne 'PerMonitorV2') {
        throw "$architecture evidence does not prove PerMonitorV2 window DPI awareness."
    }
    if ($target.PackageFamilyName -cne $ExpectedPackageFamilyName -or
        $target.PackageVersion -cne $ExpectedVersion -or
        $target.UploadPackageSha256 -ine $uploadedPackageHashes[$architecture] -or
        $target.InstallVerified -ne $true -or
        $target.FirstLaunchPassed -ne $true) {
        throw "$architecture install or first-launch evidence does not match the exact upload."
    }
    $signedPackagePath = Resolve-EvidencePath -EvidenceRoot $evidenceRoot `
        -RelativePath $target.WackInputPackage -Description "$architecture WACK input package"
    $signedPackageHash = (Get-FileHash -LiteralPath $signedPackagePath -Algorithm SHA256).Hash
    if ($signedPackageHash -ine $target.WackInputPackageSha256) {
        throw "$architecture locally signed WACK input hash does not match the evidence manifest."
    }
    if ($target.InstalledPackageSha256 -ine $signedPackageHash) {
        throw "$architecture installed package hash does not match the exact WACK input package."
    }
    Assert-StoreSignedPackage `
        -UnsignedPackagePath $expectedPackages[$architecture] `
        -SignedPackagePath $signedPackagePath `
        -ExpectedArchitecture $architecture `
        -ExpectedPackageName $ExpectedPackageName `
        -ExpectedDisplayName $ExpectedDisplayName `
        -ExpectedPublisher $ExpectedPublisher `
        -ExpectedPublisherDisplayName $ExpectedPublisherDisplayName `
        -ExpectedVersion $ExpectedVersion `
        -SignatureVerificationTool $SignToolPath
    if ([string]$target.PackageFullName -cnotlike "$ExpectedPackageName`_$ExpectedVersion`_$architecture`_*" -or
        [string]::IsNullOrWhiteSpace([string]$target.WackVersion)) {
        throw "$architecture installed package full name or WACK version is missing or mismatched."
    }
    if ($target.WackExitCode -ne 0) {
        throw "$architecture App Certification Kit exit code was $($target.WackExitCode), not zero."
    }
    $reportPath = Resolve-EvidencePath -EvidenceRoot $evidenceRoot -RelativePath $target.WackReport `
        -Description "$architecture WACK report"
    $reportVerifier = Join-Path $PSScriptRoot 'Test-StoreWackReport.ps1'
    $reportSummary = & $reportVerifier `
        -Report $reportPath `
        -ExpectedArchitecture $architecture `
        -ExpectedPackageName $ExpectedPackageName `
        -ExpectedDisplayName $ExpectedDisplayName `
        -ExpectedPublisher $ExpectedPublisher `
        -ExpectedPublisherDisplayName $ExpectedPublisherDisplayName `
        -ExpectedPackageFullName $target.PackageFullName `
        -ExpectedVersion $ExpectedVersion `
        -ExpectedSha256 $target.WackReportSha256 `
        -EvidenceChecksJson (ConvertTo-Json -InputObject @($target.Checks) -Depth 8 -Compress) `
        -EvidenceFindingsJson (ConvertTo-Json -InputObject @($target.Findings) -Depth 8 -Compress) |
        ConvertFrom-Json -ErrorAction Stop
    foreach ($field in @(
        'OverallResult', 'ReportVersion', 'PackageName', 'PackageVersion',
        'DisplayName', 'PublisherDisplayName', 'ToolsetArchitecture',
        'OperatingSystem', 'OperatingSystemVersion', 'ReportGenerated', 'PartialRun'
    )) {
        $evidenceField = "Wack$field"
        if ([string]$target.$evidenceField -cne [string]$reportSummary.$field) {
            throw "$architecture WACK report metadata '$field' does not match the evidence manifest."
        }
    }
    if (-not $reportSummary.Passing) {
        throw "$architecture WACK report contains a non-passing overall result or test result."
    }
}
if (-not $seenArchitectures.ContainsKey('x64') -or -not $seenArchitectures.ContainsKey('arm64')) {
    throw 'Qualification evidence is missing a native x64 or ARM64 target.'
}

Write-Output "Store upload SHA256: $uploadHash"
Write-Output "x64 package SHA256: $($uploadedPackageHashes.x64)"
Write-Output "ARM64 package SHA256: $($uploadedPackageHashes.arm64)"
Write-Output 'Store upload contents, build evidence, and qualification evidence match the supplied identity and native target evidence.'
Write-Output 'This verifier is read-only; it does not install, sign, launch WACK, or access a user package profile.'

[CmdletBinding(DefaultParameterSetName = 'Reserved')]
param(
    [Parameter(Mandatory)][string]$X64Package,
    [Parameter(Mandatory)][string]$Arm64Package,
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][string]$Upload,
    [Parameter(Mandatory, ParameterSetName = 'Reserved')][string]$ExpectedPackageName,
    [Parameter(Mandatory, ParameterSetName = 'Reserved')][string]$ExpectedPublisher,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [Parameter(Mandatory, ParameterSetName = 'Reserved')][string]$ExpectedDisplayName,
    [Parameter(Mandatory, ParameterSetName = 'Reserved')][string]$ExpectedPublisherDisplayName,
    [Parameter(Mandatory, ParameterSetName = 'LocalValidation')][switch]$LocalValidation
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-ArchiveMembers($Archive, [string[]]$Names) {
    if ($Archive.Entries.Count -ne $Names.Count) { throw 'Unexpected archive member count.' }
    foreach ($name in $Names) {
        $entry = $Archive.GetEntry($name)
        if (-not $entry -or $entry.Length -eq 0) { throw "Missing or empty archive member: $name" }
    }
}

function Assert-EntryHash($Entry, [string]$Hash) {
    $stream = $Entry.Open()
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -cne $Hash) {
            throw "Substituted archive member: $($Entry.FullName)"
        }
    } finally { $stream.Dispose() }
}

$bundleName = 'MediaMatch-unsigned.msixbundle'
$wrapperName = 'MediaMatch.msixupload'
if ($LocalValidation) {
    $bundleName = 'LOCAL-VALIDATION-ONLY.msixbundle'
    $wrapperName = 'LOCAL-VALIDATION-ONLY.zip'
    $ExpectedPackageName = 'MediaMatch.StoreIdentityPending'
    $ExpectedPublisher = 'CN=AppPublisher'
}
$hashes = [ordered]@{}
$hashes[$bundleName] = (Get-FileHash -LiteralPath $Bundle -Algorithm SHA256).Hash
$wrapper = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Upload))
try {
    Assert-ArchiveMembers $wrapper @($bundleName)
    Assert-EntryHash $wrapper.GetEntry($bundleName) $hashes[$bundleName]
} finally { $wrapper.Dispose() }

# The reopened upload contains this exact bundle. Stream its members rather
# than extracting arbitrary names or buffering two self-contained MSIXes.
$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Bundle))
try {
    $manifestName = 'AppxMetadata/AppxBundleManifest.xml'
    Assert-ArchiveMembers $archive @(
        $manifestName, 'AppxBlockMap.xml', '[Content_Types].xml', 'MediaMatch-x64.msix', 'MediaMatch-arm64.msix'
    )
    $stream = $archive.GetEntry($manifestName).Open()
    try {
        $manifest = [xml]::new()
        $manifest.Load($stream)
    } finally { $stream.Dispose() }
    $id = $manifest.Bundle.Identity
    if ($id.Name -cne $ExpectedPackageName -or $id.Publisher -cne $ExpectedPublisher -or
        $id.Version -cne $ExpectedVersion) { throw 'Bundle identity or version mismatch.' }

    $members = @($manifest.Bundle.Packages.Package)
    if ($members.Count -ne 2) { throw 'Expected two application packages in bundle manifest.' }
    $expected = @{
        ExpectedPackageName = $ExpectedPackageName
        ExpectedPublisher = $ExpectedPublisher
        ExpectedVersion = $ExpectedVersion
        ExpectedDisplayName = $ExpectedDisplayName
        ExpectedPublisherDisplayName = $ExpectedPublisherDisplayName
    }
    if ($LocalValidation) { $expected = @{ AllowUnreservedIdentity = $true; ExpectedVersion = $ExpectedVersion } }
    foreach ($arch in 'x64','arm64') {
        $name = "MediaMatch-$arch.msix"
        $member = @($members | Where-Object Architecture -CEQ $arch)
        if ($member.Count -ne 1 -or $member[0].Type -cne 'application' -or
            $member[0].FileName -cne $name -or $member[0].Version -cne $ExpectedVersion) {
            throw "Bundle manifest does not describe the expected $arch package and version."
        }
        $source = if ($arch -eq 'x64') { $X64Package } else { $Arm64Package }
        & (Join-Path $PSScriptRoot 'Test-StorePayload.ps1') -Package $source -Architecture $arch @expected | Out-Null
        $hashes[$name] = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        Assert-EntryHash $archive.GetEntry($name) $hashes[$name]
    }
} finally { $archive.Dispose() }
$hashes[$wrapperName] = (Get-FileHash -LiteralPath $Upload -Algorithm SHA256).Hash
return $hashes

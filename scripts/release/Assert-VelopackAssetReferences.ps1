[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ReleaseDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ReleaseDirectory -PathType Container)) {
    throw "Velopack release directory not found: $ReleaseDirectory"
}
$fileNames = @(Get-ChildItem -LiteralPath $ReleaseDirectory -File |
    ForEach-Object Name |
    Sort-Object -Unique)

function Assert-Reference {
    param(
        [Parameter(Mandatory)]
        [string]$Source,
        [Parameter(Mandatory)]
        [string]$Name
    )

    if ([string]::IsNullOrWhiteSpace($Name)) {
        throw "$Source contains an empty asset reference."
    }
    $leafName = [System.IO.Path]::GetFileName($Name)
    if ($leafName -cne $Name -or $Name.Contains('\') -or $Name.Contains('/')) {
        throw "$Source contains a non-flat asset reference: $Name"
    }
    if ($Name -notin $fileNames) {
        throw "$Source references missing staged asset '$Name'."
    }
}

$assetManifests = @(Get-ChildItem -LiteralPath $ReleaseDirectory -File |
    Where-Object Name -like 'assets.*.json')
if ($assetManifests.Count -ne 1) {
    throw "Expected one assets manifest, found $($assetManifests.Count)."
}
foreach ($manifest in $assetManifests) {
    $assets = @(Get-Content -LiteralPath $manifest.FullName -Raw |
        ConvertFrom-Json -ErrorAction Stop)
    foreach ($type in @('Installer', 'Full', 'Portable')) {
        $typed = @($assets | Where-Object Type -eq $type)
        if ($typed.Count -ne 1) {
            throw "$($manifest.Name) must contain exactly one $type reference, " +
                "found $($typed.Count)."
        }
    }
    foreach ($asset in $assets) {
        Assert-Reference -Source $manifest.Name -Name ([string]$asset.RelativeFileName)
    }
}

$smallUpdates = @($fileNames | Where-Object { $_ -like '*-delta.nupkg' })
if ($smallUpdates.Count -gt 1) {
    throw "Expected at most one small update, found $($smallUpdates.Count)."
}
$packageNames = @($fileNames | Where-Object { $_ -like '*.nupkg' })

$releaseManifests = @(Get-ChildItem -LiteralPath $ReleaseDirectory -File |
    Where-Object Name -like 'releases.*.json')
if ($releaseManifests.Count -ne 1) {
    throw "Expected one releases manifest, found $($releaseManifests.Count)."
}
foreach ($manifest in $releaseManifests) {
    $release = Get-Content -LiteralPath $manifest.FullName -Raw |
        ConvertFrom-Json -ErrorAction Stop
    $assets = @($release.Assets)
    if ($assets.Count -eq 0) {
        throw "$($manifest.Name) contains no asset references."
    }
    foreach ($asset in $assets) {
        Assert-Reference -Source $manifest.Name -Name ([string]$asset.FileName)
    }
    # The updater reads only this list, so a package missing here would never be offered.
    $listed = @($assets | ForEach-Object { [string]$_.FileName } | Sort-Object -Unique)
    if (($listed -join "`n") -cne ($packageNames -join "`n")) {
        throw "$($manifest.Name) must list every package once: $($packageNames -join ', ')."
    }
    foreach ($name in $smallUpdates) {
        $entry = @($assets | Where-Object FileName -CEQ $name)
        $actual = (Get-FileHash -LiteralPath (Join-Path $ReleaseDirectory $name) -Algorithm SHA256).Hash
        if ($entry.Count -ne 1 -or $entry[0].Type -cne 'Delta' -or $entry[0].SHA256 -ne $actual) {
            throw "$($manifest.Name) does not describe the small update $name."
        }
    }
}

$releaseIndexes = @(Get-ChildItem -LiteralPath $ReleaseDirectory -File |
    Where-Object Name -like 'RELEASES-*')
if ($releaseIndexes.Count -ne 1) {
    throw "Expected one RELEASES index, found $($releaseIndexes.Count)."
}
foreach ($index in $releaseIndexes) {
    $entryCount = 0
    foreach ($line in Get-Content -LiteralPath $index.FullName) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }
        $fields = @($line.Trim() -split '\s+')
        if ($fields.Count -ne 3 -or $fields[0] -notmatch '^[0-9a-fA-F]{40}$' -or
            $fields[2] -notmatch '^[0-9]+$') {
            throw "Invalid $($index.Name) entry: $line"
        }
        Assert-Reference -Source $index.Name -Name $fields[1]
        $entryCount++
    }
    if ($entryCount -eq 0) {
        throw "$($index.Name) contains no release entries."
    }
}

Write-Output 'All Velopack manifest and index references resolve within the staged release.'

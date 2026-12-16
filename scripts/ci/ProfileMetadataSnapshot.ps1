param(
    [Parameter(Mandatory)]
    [ValidateSet('Before', 'After')]
    [string]$Phase,

    [string]$ProfileRoot,

    [string]$SnapshotPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-MediaMatchProfileSnapshot {
    param([Parameter(Mandatory)][string]$Root)

    if (-not (Test-Path -LiteralPath $Root)) {
        return @{
            exists = $false
            entries = @()
        }
    }

    $rootItem = Get-Item -LiteralPath $Root -Force
    $rootFull = $rootItem.FullName
    $rootMetadata = [ordered]@{
        path = '.'
        type = 'directory'
        size = 0
        lastWriteTimeUtcTicks = [int64]$rootItem.LastWriteTimeUtc.Ticks
    }
    $entries = @(
        $rootMetadata
        Get-ChildItem -LiteralPath $rootFull -Force -Recurse |
            Sort-Object -Property FullName |
            ForEach-Object {
                $relativePath = [IO.Path]::GetRelativePath($rootFull, $_.FullName).Replace('\', '/')
                [ordered]@{
                    path = $relativePath
                    type = if ($_.PSIsContainer) { 'directory' } else { 'file' }
                    size = if ($_.PSIsContainer) { 0 } else { [int64]$_.Length }
                    lastWriteTimeUtcTicks = [int64]$_.LastWriteTimeUtc.Ticks
                }
            }
    )

    return @{
        exists = $true
        entries = $entries
    }
}

if ([string]::IsNullOrWhiteSpace($ProfileRoot)) {
    $isCi = ($env:CI -eq 'true') -or (-not [string]::IsNullOrWhiteSpace($env:GITHUB_ACTIONS))
    if (-not $isCi) {
        throw 'ProfileRoot is required outside CI. Never run this control against the real profile.'
    }

    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $ProfileRoot = Join-Path $env:LOCALAPPDATA 'MediaMatch'
    } elseif ($IsWindows) {
        throw 'LOCALAPPDATA is unavailable; supply ProfileRoot explicitly.'
    } elseif (-not [string]::IsNullOrWhiteSpace($env:XDG_CONFIG_HOME)) {
        $ProfileRoot = Join-Path $env:XDG_CONFIG_HOME 'MediaMatch'
    } elseif ($IsMacOS) {
        $ProfileRoot = Join-Path $env:HOME 'Library/Application Support/MediaMatch'
    } elseif (-not [string]::IsNullOrWhiteSpace($env:HOME)) {
        $ProfileRoot = Join-Path $env:HOME '.config/MediaMatch'
    } else {
        throw 'The CI profile location could not be determined; supply ProfileRoot explicitly.'
    }
}

if ([string]::IsNullOrWhiteSpace($SnapshotPath)) {
    $snapshotDirectory = if (-not [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) {
        $env:RUNNER_TEMP
    } else {
        $env:TEMP
    }
    if ([string]::IsNullOrWhiteSpace($snapshotDirectory)) {
        throw 'SnapshotPath is required when TEMP and RUNNER_TEMP are unavailable.'
    }
    $SnapshotPath = Join-Path $snapshotDirectory 'MediaMatch-profile-metadata.json'
}

$snapshotDirectory = Split-Path -Parent $SnapshotPath
if (-not [string]::IsNullOrWhiteSpace($snapshotDirectory)) {
    New-Item -ItemType Directory -Force -Path $snapshotDirectory | Out-Null
}

if ($Phase -eq 'Before') {
    $metadata = Get-MediaMatchProfileSnapshot -Root $ProfileRoot
    [ordered]@{
        schemaVersion = 1
        exists = $metadata.exists
        entries = @($metadata.entries)
    } | ConvertTo-Json -Depth 5 |
        Set-Content -LiteralPath $SnapshotPath -Encoding utf8
    return
}

if (-not (Test-Path -LiteralPath $SnapshotPath -PathType Leaf)) {
    throw "Profile metadata snapshot is missing: $SnapshotPath"
}

$before = Get-Content -LiteralPath $SnapshotPath -Raw | ConvertFrom-Json
$after = Get-MediaMatchProfileSnapshot -Root $ProfileRoot
$failures = [System.Collections.Generic.List[string]]::new()

if (-not [bool]$before.exists -and [bool]$after.exists) {
    $failures.Add('profile appeared')
}

if ([bool]$before.exists -and -not [bool]$after.exists) {
    $failures.Add('profile removed')
}

$beforeByPath = @{}
foreach ($entry in @($before.entries)) {
    $beforeByPath[$entry.path] = $entry
}

$afterByPath = @{}
foreach ($entry in @($after.entries)) {
    $afterByPath[$entry.path] = $entry
}

foreach ($path in @($afterByPath.Keys | Sort-Object)) {
    if (-not $beforeByPath.ContainsKey($path)) {
        $failures.Add("added: $path")
    } elseif (
        [string]$beforeByPath[$path].type -ne [string]$afterByPath[$path].type -or
        [int64]$beforeByPath[$path].size -ne [int64]$afterByPath[$path].size -or
        [int64]$beforeByPath[$path].lastWriteTimeUtcTicks -ne
            [int64]$afterByPath[$path].lastWriteTimeUtcTicks
    ) {
        $failures.Add("changed: $path")
    }
}

foreach ($path in @($beforeByPath.Keys | Sort-Object)) {
    if (-not $afterByPath.ContainsKey($path)) {
        $failures.Add("removed: $path")
    }
}

if ($failures.Count -gt 0) {
    $failureText = $failures -join [Environment]::NewLine
    throw "MediaMatch real-profile metadata changed:$([Environment]::NewLine)$failureText"
}

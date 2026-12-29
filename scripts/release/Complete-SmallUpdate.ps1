<#
.SYNOPSIS
Checks the small update that vpk built, and leaves only the new version in the Velopack output.
.DESCRIPTION
Applies the small update to the previous package, which must give exactly the files of the new package. Then it
removes the previous package from the output and the feed, because each GitHub release lists only its own files.
#>
[CmdletBinding()]
param(
    # Velopack's updater, which also applies small updates on people's computers. 'vpk delta patch' is not the
    # same: it keeps files that the new version removed.
    [Parameter(Mandatory)]
    [string]$UpdaterPath,
    [Parameter(Mandatory)]
    [string]$OutputDirectory,
    # The previous full package, inside the output directory.
    [Parameter(Mandatory)]
    [string]$BasePackage,
    [Parameter(Mandatory)]
    [string]$Version,
    [Parameter(Mandatory)]
    [string]$Channel
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-PayloadHash([string]$Path) {
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($entry in $archive.Entries | Where-Object {
            $_.Name -and $_.FullName.StartsWith('lib/app/', [StringComparison]::Ordinal)
        }) {
            $stream = $entry.Open()
            try {
                "$((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash) $($entry.FullName)"
            }
            finally {
                $stream.Dispose()
            }
        }
    }
    finally {
        $archive.Dispose()
    }
}

# The updater needs full paths.
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$BasePackage = (Resolve-Path -LiteralPath $BasePackage).Path
$smallUpdates = @(Get-ChildItem -LiteralPath $OutputDirectory -File -Filter '*-delta.nupkg')
if ($smallUpdates.Count -ne 1) {
    throw "Expected one small update from $(Split-Path $BasePackage -Leaf), found $($smallUpdates.Count)."
}

$fullPackage = Join-Path $OutputDirectory "MediaMatch.Desktop-$Version-$Channel-full.nupkg"
$rebuilt = Join-Path ([System.IO.Path]::GetTempPath()) "mediamatch-rebuilt-$([guid]::NewGuid().ToString('N')).nupkg"
try {
    # The updater has no console window, so only the pipeline makes PowerShell wait for it.
    & $UpdaterPath patch --old $BasePackage --delta $smallUpdates[0].FullName --output $rebuilt | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Applying $($smallUpdates[0].Name) failed with exit code $LASTEXITCODE."
    }
    $difference = @(Compare-Object -CaseSensitive (Get-PayloadHash $fullPackage) (Get-PayloadHash $rebuilt))
    if ($difference.Count -ne 0) {
        throw "The small update does not rebuild version $Version`: $($difference.InputObject -join ', ')"
    }
}
finally {
    Remove-Item -LiteralPath $rebuilt -Force -ErrorAction SilentlyContinue
}

Remove-Item -LiteralPath $BasePackage -Force
$feedPath = Join-Path $OutputDirectory "releases.$Channel.json"
$feed = Get-Content -LiteralPath $feedPath -Raw | ConvertFrom-Json
$feed.Assets = @($feed.Assets | Where-Object Version -CEQ $Version)
if ((@($feed.Assets.Type | Sort-Object) -join ',') -cne 'Delta,Full') {
    throw "The feed of version $Version must list one full package and one small update."
}
$feed | ConvertTo-Json -Depth 8 -Compress | Set-Content -LiteralPath $feedPath -Encoding utf8 -NoNewline
$indexPath = Join-Path $OutputDirectory "RELEASES-$Channel"
@(Get-Content -LiteralPath $indexPath | Where-Object { $_ -match "MediaMatch\.Desktop-$([regex]::Escape($Version))-" }) |
    Set-Content -LiteralPath $indexPath -Encoding utf8
Write-Output "Small update: $($smallUpdates[0].Length) bytes instead of $((Get-Item -LiteralPath $fullPackage).Length)."

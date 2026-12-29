[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$listed = @(
    "MediaMatch-CLI-$Version-win-x64.zip"
    "MediaMatch-CLI-$Version-win-arm64.zip"
    "MediaMatch-CLI-$Version-linux-x64.tar.gz"
    "MediaMatch-CLI-$Version-osx-arm64.tar.gz"
    'install.sh'
)
$expected = @($listed + 'SHA256SUMS' | Sort-Object)
$actual = @(Get-ChildItem -LiteralPath $Source -Force | ForEach-Object Name | Sort-Object)
if (($actual -join "`n") -cne ($expected -join "`n")) {
    throw "CLI release files differ. Expected: $($expected -join ', '). Found: $($actual -join ', ')."
}

$sums = @(Get-Content -LiteralPath (Join-Path $Source 'SHA256SUMS'))
if ($sums.Count -ne $listed.Count) {
    throw "SHA256SUMS lists $($sums.Count) files, expected $($listed.Count)."
}
foreach ($name in $listed) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $Source $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sums -cnotcontains "$hash  $name") {
        throw "$name does not match SHA256SUMS."
    }
}
foreach ($name in $expected) {
    if (Test-Path -LiteralPath (Join-Path $Destination $name)) {
        throw "The release already contains $name."
    }
}
foreach ($name in $expected) {
    Copy-Item -LiteralPath (Join-Path $Source $name) -Destination $Destination
}

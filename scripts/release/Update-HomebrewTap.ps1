[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Formula,
    [Parameter(Mandatory)][string]$Tap,
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z')][string]$Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-FormulaVersion([byte[]]$Bytes, [string]$Source) {
    $text = [Text.Encoding]::UTF8.GetString($Bytes)
    $versions = @([regex]::Matches($text, '/releases/download/v(\d+\.\d+\.\d+)/') |
        ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
    if ($versions.Count -ne 1) { throw "Expected one release version in $Source, found $($versions.Count)." }
    [version]$versions[0]
}

$generated = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Formula).Path)
$generatedVersion = Get-FormulaVersion $generated 'the generated formula'
if ($generatedVersion -ne [version]$Version) {
    throw "The generated formula is for $generatedVersion, not $Version."
}

$target = Join-Path $Tap 'Formula/mediamatch.rb'
if (Test-Path -LiteralPath $target -PathType Leaf) {
    $current = [IO.File]::ReadAllBytes($target)
    $currentVersion = Get-FormulaVersion $current 'the tap formula'
    if ($currentVersion -gt $generatedVersion) {
        throw "The tap already has mediamatch $currentVersion; refusing to downgrade to $Version."
    }
    if ($currentVersion -eq $generatedVersion) {
        if ([Convert]::ToBase64String($current) -ceq [Convert]::ToBase64String($generated)) { return 'current' }
        throw "The tap has a different formula for $Version; refusing to replace a published formula."
    }
}

New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
[IO.File]::WriteAllBytes($target, $generated)
'updated'

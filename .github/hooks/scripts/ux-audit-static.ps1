[CmdletBinding()]
param(
    [string]$Root = (git rev-parse --show-toplevel 2>$null),
    [Parameter()][AllowEmptyCollection()][string[]]$Files = @(),
    [string]$FilesFrom,
    [string]$OutputJson
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ux-audit-core.ps1')
if (-not $Root) { throw 'Not inside a git repository.' }
$Root = [IO.Path]::GetFullPath($Root)
if ($FilesFrom) {
    $FilesFromFiles = @()
    if (Test-Path -LiteralPath $FilesFrom -PathType Leaf) {
        $FilesFromFiles = @(
            Get-Content -LiteralPath $FilesFrom -Encoding utf8 |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        )
    }
    $Files = @($Files) + $FilesFromFiles
}
$result = Invoke-UxStaticAudit -Root $Root -Files @($Files)
$json = $result | ConvertTo-Json -Depth 8
if ($OutputJson) {
    $outputDirectory = Split-Path -Parent $OutputJson
    if ($outputDirectory) { New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null }
    Set-Content -LiteralPath $OutputJson -Value $json -Encoding utf8
}
$json

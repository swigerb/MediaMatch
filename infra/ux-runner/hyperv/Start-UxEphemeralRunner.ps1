[CmdletBinding()]
param(
    [string]$RunnerRoot = 'C:\actions-runner',
    [string]$ConfigurationPath = 'C:\ProgramData\MediaMatchUxRunner\jitconfig.txt'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    if (-not (Test-Path -LiteralPath $ConfigurationPath -PathType Leaf)) {
        throw "JIT configuration is unavailable at '$ConfigurationPath'."
    }
    $jitConfiguration = (Get-Content -LiteralPath $ConfigurationPath -Raw).Trim()
    if ([string]::IsNullOrWhiteSpace($jitConfiguration)) {
        throw 'JIT configuration is empty.'
    }
    Remove-Item -LiteralPath $ConfigurationPath -Force
    if (Test-Path -LiteralPath (Join-Path $RunnerRoot '.runner') -PathType Leaf) {
        throw 'The golden runner image must never contain a persistent .runner registration.'
    }
    Push-Location $RunnerRoot
    try {
        & .\run.cmd --jitconfig $jitConfiguration
        if ($LASTEXITCODE -ne 0) {
            throw "The ephemeral Actions runner failed with exit $LASTEXITCODE."
        }
    } finally {
        Pop-Location
    }
} finally {
    Remove-Item -LiteralPath $ConfigurationPath -Force -ErrorAction SilentlyContinue
    $jitConfiguration = $null
    [GC]::Collect()
}

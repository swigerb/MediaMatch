[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string[]]$Arguments,
    [string]$GhPath,
    [double]$WaitSeconds = 120,
    [double]$PollIntervalSeconds = 5
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($GhPath)) {
    $command = Get-Command gh -CommandType Application -ErrorAction Stop |
        Select-Object -First 1
    $GhPath = $command.Source
}
if (-not (Test-Path -LiteralPath $GhPath -PathType Leaf)) {
    throw "GitHub CLI not found: $GhPath"
}
if ($WaitSeconds -lt 0) {
    throw 'WaitSeconds must be greater than or equal to zero.'
}
if ($PollIntervalSeconds -le 0) {
    throw 'PollIntervalSeconds must be greater than zero.'
}

$deadline = [DateTimeOffset]::UtcNow.AddSeconds($WaitSeconds)
do {
    $previousNativePreference = $PSNativeCommandUseErrorActionPreference
    try {
        $PSNativeCommandUseErrorActionPreference = $false
        $output = @(& $GhPath release @Arguments 2>&1)
        $exitCode = $LASTEXITCODE
    } finally {
        $PSNativeCommandUseErrorActionPreference = $previousNativePreference
    }
    if ($exitCode -eq 0) {
        $output | ForEach-Object { Write-Output $_ }
        return
    }

    $detail = ($output | Out-String).Trim()
    if ($detail -notmatch '(?im)^\s*release not found\s*$') {
        throw "gh release $($Arguments -join ' ') failed with exit code " +
            "$exitCode$(if ($detail) { ": $detail" })"
    }
    $remaining = $deadline - [DateTimeOffset]::UtcNow
    if ($remaining -le [TimeSpan]::Zero) {
        throw 'Timed out waiting for the new draft release to become visible. ' +
            "Last gh error: $detail"
    }
    Start-Sleep -Milliseconds ([Math]::Max(
        1,
        [Math]::Ceiling([Math]::Min(
            $remaining.TotalMilliseconds,
            $PollIntervalSeconds * 1000))))
} while ($true)

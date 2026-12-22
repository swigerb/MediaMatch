[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Repository,
    [Parameter(Mandatory)]
    [string]$Tag,
    [Parameter(Mandatory)]
    [string]$ExpectedTargetSha,
    [Parameter(Mandatory)]
    [bool]$ExpectedPrerelease,
    [long]$ExpectedReleaseId = 0,
    [string[]]$ExpectedAssetNames = @(),
    [switch]$RequireNoAssets,
    [double]$WaitSeconds = 0,
    [double]$PollIntervalSeconds = 5,
    [string]$GhPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($ExpectedTargetSha -notmatch '^[0-9a-fA-F]{40}$') {
    throw 'ExpectedTargetSha must be a full 40-character commit SHA.'
}
if ($WaitSeconds -lt 0) {
    throw 'WaitSeconds must be greater than or equal to zero.'
}
if ($PollIntervalSeconds -le 0) {
    throw 'PollIntervalSeconds must be greater than zero.'
}
$stateArguments = @{
    Repository = $Repository
    Tag = $Tag
}
if (-not [string]::IsNullOrWhiteSpace($GhPath)) {
    $stateArguments.GhPath = $GhPath
}
$deadline = [DateTimeOffset]::UtcNow.AddSeconds($WaitSeconds)
$expectedAssets = @($ExpectedAssetNames | Sort-Object)

while ($true) {
    $state = & (Join-Path $PSScriptRoot 'Get-GitHubReleaseState.ps1') @stateArguments
    if ($state.state -eq 'absent') {
        $remaining = $deadline - [DateTimeOffset]::UtcNow
        if ($remaining -gt [TimeSpan]::Zero) {
            Start-Sleep -Milliseconds ([Math]::Max(
                1,
                [Math]::Ceiling(
                    [Math]::Min(
                        $remaining.TotalMilliseconds,
                        $PollIntervalSeconds * 1000))))
            continue
        }
        if ($WaitSeconds -gt 0) {
            throw "Timed out after $WaitSeconds seconds waiting for release '$Tag'. " +
                'Last observed state: absent.'
        }
        throw "Release '$Tag' is absent, expected a draft."
    }
    if ($state.state -ne 'draft') {
        throw "Release '$Tag' is $($state.state), expected a draft."
    }

    $release = $state.release
    if ($release.tag_name -cne $Tag) {
        throw "Draft release tag '$($release.tag_name)' does not equal '$Tag'."
    }
    if (-not $release.draft) {
        throw "Release '$Tag' must have its draft flag set."
    }
    if ([bool]$release.prerelease -ne $ExpectedPrerelease) {
        throw "Draft release '$Tag' prerelease flag is " +
            "$([bool]$release.prerelease), expected $ExpectedPrerelease."
    }
    if ($release.target_commitish -cne $ExpectedTargetSha) {
        throw "Draft release '$Tag' targets '$($release.target_commitish)', " +
            "expected '$ExpectedTargetSha'."
    }
    if ($ExpectedReleaseId -ne 0 -and [long]$release.id -ne $ExpectedReleaseId) {
        throw "Draft release '$Tag' changed identity from $ExpectedReleaseId to $($release.id)."
    }

    $actualAssets = @($release.assets | ForEach-Object name | Sort-Object)
    if ($RequireNoAssets) {
        if ($actualAssets.Count -ne 0) {
            throw "Draft release '$Tag' unexpectedly contains assets before upload: $(
                $actualAssets -join ', ')"
        }
    } elseif ($expectedAssets.Count -ne 0) {
        if (($actualAssets -join "`n") -cne ($expectedAssets -join "`n")) {
            $isStrictSubset = $actualAssets.Count -lt $expectedAssets.Count -and
                @($actualAssets | Where-Object {
                    $_ -cnotin $expectedAssets
                }).Count -eq 0
            $remaining = $deadline - [DateTimeOffset]::UtcNow
            if ($isStrictSubset -and $remaining -gt [TimeSpan]::Zero) {
                Start-Sleep -Milliseconds ([Math]::Max(
                    1,
                    [Math]::Ceiling(
                        [Math]::Min(
                            $remaining.TotalMilliseconds,
                            $PollIntervalSeconds * 1000))))
                continue
            }
            if ($WaitSeconds -gt 0 -and $isStrictSubset) {
                throw "Timed out after $WaitSeconds seconds waiting for release '$Tag' " +
                    "assets. Last observed state: draft with assets " +
                    "'$($actualAssets -join ', ')'; expected '$($expectedAssets -join ', ')'."
            }
            throw "Draft release '$Tag' asset set differs. Missing or unexpected assets."
        }
    }
    $release
    break
}

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Repository,
    [Parameter(Mandatory)]
    [string]$Tag,
    [Parameter(Mandatory)]
    [string]$ExpectedTargetSha,
    [long]$ExpectedReleaseId = 0,
    [string[]]$ExpectedAssetNames = @(),
    [switch]$RequireNoAssets,
    [string]$GhPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($ExpectedTargetSha -notmatch '^[0-9a-fA-F]{40}$') {
    throw 'ExpectedTargetSha must be a full 40-character commit SHA.'
}
$stateArguments = @{
    Repository = $Repository
    Tag = $Tag
}
if (-not [string]::IsNullOrWhiteSpace($GhPath)) {
    $stateArguments.GhPath = $GhPath
}
$state = & (Join-Path $PSScriptRoot 'Get-GitHubReleaseState.ps1') @stateArguments
if ($state.state -ne 'draft') {
    throw "Release '$Tag' is $($state.state), expected a draft."
}
$release = $state.release
if ($release.tag_name -cne $Tag) {
    throw "Draft release tag '$($release.tag_name)' does not equal '$Tag'."
}
if (-not $release.draft -or -not $release.prerelease) {
    throw "Draft release '$Tag' must have draft and prerelease flags set."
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
} elseif ($ExpectedAssetNames.Count -ne 0) {
    $expectedAssets = @($ExpectedAssetNames | Sort-Object)
    if (($actualAssets -join "`n") -cne ($expectedAssets -join "`n")) {
        throw "Draft release '$Tag' asset set differs. Missing or unexpected assets."
    }
}

$release

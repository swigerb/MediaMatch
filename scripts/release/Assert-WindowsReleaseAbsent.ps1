[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Repository,
    [Parameter(Mandatory)]
    [string]$Tag,
    [string]$GhPath,
    [string]$GitPath,
    [string]$Remote = 'origin'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$stateScript = Join-Path $PSScriptRoot 'Get-GitHubReleaseState.ps1'
$stateArguments = @{
    Repository = $Repository
    Tag = $Tag
}
if (-not [string]::IsNullOrWhiteSpace($GhPath)) {
    $stateArguments.GhPath = $GhPath
}
$state = & $stateScript @stateArguments
if ($state.state -ne 'absent') {
    throw "A $($state.state) release already exists for exact tag '$Tag'; " +
        'existing drafts and published releases must never be deleted or replaced.'
}

if ([string]::IsNullOrWhiteSpace($GitPath)) {
    $command = Get-Command git -CommandType Application -ErrorAction Stop |
        Select-Object -First 1
    $GitPath = $command.Source
}
$previousNativePreference = $PSNativeCommandUseErrorActionPreference
try {
    $PSNativeCommandUseErrorActionPreference = $false
    $tagRef = & $GitPath ls-remote --tags $Remote "refs/tags/$Tag" 2>&1
    $exitCode = $LASTEXITCODE
} finally {
    $PSNativeCommandUseErrorActionPreference = $previousNativePreference
}
if ($exitCode -ne 0) {
    throw "Unable to query $Remote for tag $Tag`: $($tagRef -join ' ')"
}
if (-not [string]::IsNullOrWhiteSpace(($tagRef -join ''))) {
    throw "Tag $Tag already exists."
}

Write-Output "Release '$Tag' is absent and no remote tag exists."

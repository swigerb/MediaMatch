[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Version -notmatch
    '^[0-9]+\.[0-9]+\.[0-9]+(?<prerelease>-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$') {
    throw "Version '$Version' is not a supported semantic version."
}

if ($Matches.ContainsKey('prerelease') -and
    -not [string]::IsNullOrWhiteSpace($Matches['prerelease'])) {
    'win-x64-preview'
}
else {
    'win-x64'
}

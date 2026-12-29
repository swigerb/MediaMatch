<#
.SYNOPSIS
Downloads the full packages that the small updates of a new release start from.
.DESCRIPTION
Uses the newest published stable release and requires a build record from this repository's release workflow for
each package. Leaves the folder empty when there is no release with in-app updates to start from.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Repository,
    [Parameter(Mandatory)]
    [string]$Version,
    [Parameter(Mandatory)]
    [string]$Destination,
    [string]$GhPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

if ([string]::IsNullOrWhiteSpace($GhPath)) {
    $GhPath = (Get-Command gh -CommandType Application | Select-Object -First 1).Source
}
New-Item -ItemType Directory -Path $Destination -Force | Out-Null
$stable = '^[0-9]+\.[0-9]+\.[0-9]+$'
if ($Version -notmatch $stable) {
    Write-Output "Version $Version is a preview, so it has no small update."
    return
}

$tags = @(& $GhPath api "repos/$Repository/releases?per_page=100" --paginate `
    --jq '.[] | select((.draft or .prerelease) | not) | .tag_name')
if ($LASTEXITCODE -ne 0) {
    throw "Cannot list the releases of $Repository."
}
$published = @($tags | Where-Object { $_ -cmatch '^v' -and $_.Substring(1) -match $stable } |
    ForEach-Object { [version]$_.Substring(1) } | Sort-Object -Descending)
if ($published.Count -ne 0 -and $published[0] -ge [version]$Version) {
    # A small update continues from the newest release, so an older line can't be continued.
    throw "Version $Version must be newer than the published version $($published[0])."
}
# Earlier versions can't update themselves and have no build records.
if ($published.Count -eq 0 -or $published[0] -lt [version]'1.3.0') {
    Write-Output "No published version can update itself to $Version, so it has no small update."
    return
}

$previous = $published[0]
$tag = "v$previous"
$sourceSha = "$(& $GhPath api "repos/$Repository/commits/$tag" --jq .sha)".Trim()
if ($LASTEXITCODE -ne 0) {
    throw "Cannot read the commit of $tag."
}
$names = 'win-x64', 'win-arm64' | ForEach-Object { "MediaMatch.Desktop-$previous-$_-full.nupkg" }
& $GhPath release download $tag --repo $Repository --dir $Destination --pattern $names[0] --pattern $names[1]
if ($LASTEXITCODE -ne 0) {
    throw "Cannot download the packages of $tag."
}
foreach ($name in $names) {
    if (-not (Test-Path -LiteralPath (Join-Path $Destination $name) -PathType Leaf)) {
        throw "Release $tag has no $name."
    }
}
& (Join-Path $PSScriptRoot 'Assert-BuildAttestation.ps1') -Directory $Destination -Repository $Repository `
    -SourceSha $sourceSha -SignerWorkflow '.github/workflows/release-windows.yml' -GhPath $GhPath
Write-Output "Small updates start from version $previous."
